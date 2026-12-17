using Dib4t.Application.Budgets;
using Dib4t.Application.Jobs;
using Dib4t.Domain.Jobs;
using Dib4t.Infrastructure.Mongo.Documents;
using Dib4t.Infrastructure.Mongo.Serialization;
using Dib4t.SharedKernel;
using Dib4t.SharedKernel.Vocabulary;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Dib4t.Infrastructure.Mongo.Repositories;

/// <summary>
/// <c>jobs</c> (legacy <c>repositories/jobRepository.js</c> and the saves of <c>routes/job.js</c>). Reads work on the
/// BSON documents, so a field that is missing stays apart from one stored <c>null</c> (§4.5 item 2) and unknown
/// fields come along (<c>isHightPriority</c>, §4.5 item 4). The populated budget, client and author (never the password
/// hash) come with the job in one command for a single job (<c>$lookup</c>) and in one query per collection for a list
/// (PLAN.md §10 Phase 6 performance check).
/// </summary>
internal sealed class MongoJobRepository(IMongoDatabase database) : IJobRepository
{
    /// <summary>
    /// The static defaults of the job schema (legacy <c>models/job.js</c>): Mongoose applies them on read, so a
    /// document without the field reads (and answers) the default, and assigning the default writes nothing.
    /// </summary>
    private static readonly Dictionary<string, BsonValue> SchemaDefaults = new(StringComparer.Ordinal)
    {
        ["invoicedPercent"] = 0,
        ["finalPrice"] = 1,
        ["state"] = JobStates.Development,
        ["orderIdentification"] = "Por preencher",
        ["isOfficialOrderIdentification"] = false,
        ["components"] = 0,
        ["automation"] = 0,
        ["materials"] = 0,
        ["others"] = 0,
        ["costNonQuality"] = 0,
        ["commentType"] = new BsonArray(),
    };

    private static readonly string[] StatisticFields = ["devStatistic", "machiningStatistic", "assemblyStatistic"];

    /// <summary>The defaults Mongoose applies on read (top level and the statistics' hours): assigning one to a field that is not stored writes nothing.</summary>
    private static readonly Dictionary<string, BsonValue> UpdateDefaults = new(
        SchemaDefaults.Concat(StatisticFields.Select(s => KeyValuePair.Create<string, BsonValue>(s + ".numberOfHoursUsed", 0))), StringComparer.Ordinal);

    private static readonly HashSet<string> KnownFields = new(StringComparer.Ordinal)
    {
        "_id", "invoicedPercent", "finalPrice", "state", "orderIdentification", "isOfficialOrderIdentification", "components", "automation",
        "materials", "others", "costNonQuality", "commentType", "budget", "createdBy", "dueDate", "startDate", "devStatistic",
        "machiningStatistic", "assemblyStatistic", "priority", "__v", "comments", "jobStatisticsDates", "deliveryDate", "invoicedBy",
    };

    /// <summary>The <c>$lookup</c> results (removed before a document is read: they are not job or budget fields).</summary>
    private const string BudgetField = "__dib4tBudget";

    private const string ClientField = "__dib4tClient";

    private const string AuthorField = "__dib4tAuthor";

    private readonly IMongoCollection<JobDocument> _jobs = database.Collection<JobDocument>();
    private readonly IMongoCollection<BsonDocument> _raw = database.GetCollection<BsonDocument>(MongoCollectionNames.Jobs);
    private readonly IMongoCollection<BudgetDocument> _budgets = database.Collection<BudgetDocument>();
    private readonly IMongoCollection<BusinessEntityDocument> _entities = database.Collection<BusinessEntityDocument>();

    public async Task<Job> InsertAsync(NewJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        // new Job({ budget, createdBy, ...req.body }) + setNewStatistics(tasks): JobDocument's member order is the
        // legacy one (defaults, then budget, createdBy, dueDate, startDate, the statistics, priority, __v); the costs
        // are 0, deviation = budgeted hours, each statistic gets a new _id after its fields.
        var document = new JobDocument
        {
            Id = ObjectId.GenerateNewId(),
            FinalPrice = job.FinalPrice,
            State = job.State,
            OrderIdentification = job.OrderIdentification,
            IsOfficialOrderIdentification = job.IsOfficialOrderIdentification,
            Budget = ObjectId.Parse(job.BudgetId),
            CreatedBy = job.CreatedBy,
            DueDate = job.DueDate,
            StartDate = job.StartDate,
            DevStatistic = new JobDevStatisticDocument { BudgetedHours = job.DevelopmentHours, Deviation = job.DevelopmentHours },
            MachiningStatistic = new JobMachiningStatisticDocument { BudgetedHours = job.MachiningHours, Deviation = job.MachiningHours },
            AssemblyStatistic = new JobAssemblyStatisticDocument { BudgetedHours = job.AssemblyHours, Deviation = job.AssemblyHours },
            Priority = JobPriorities.Medium,
            Version = 0,
        };
        await _jobs.InsertOneAsync(document, cancellationToken: cancellationToken);
        return ToDomain(document.ToBsonDocument());
    }

    public async Task<PopulatedJob?> FindByIdAsync(string id, JobPopulation populate, CancellationToken cancellationToken)
    {
        var found = await _raw.Aggregate<BsonDocument>(
            Pipeline(new BsonDocument("_id", ObjectId.Parse(id)), populate, limit: 1),
            cancellationToken: cancellationToken).FirstOrDefaultAsync(cancellationToken);
        return found is null ? null : Populated(found, populate);
    }

    public async Task<IReadOnlyList<PopulatedJob>> ListAsync(JobFilter filter, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // sort({ dueDate: 1 }) as a stable sort of the natural order: a missing/null date first (MongoDB's order),
        // equal dates keep the collection's order (what the legacy golden file and a collection scan give).
        var found = await _raw.Find(Filter(filter)).ToListAsync(cancellationToken);
        var sorted = found.Select((document, index) => (document, index))
            .OrderBy(e => e.document.TryGetValue("dueDate", out var due) && due.IsValidDateTime ? due.AsBsonDateTime.MillisecondsSinceEpoch : long.MinValue)
            .ThenBy(e => e.index)
            .Take(limit)
            .Select(e => ToDomain(Hydrate(e.document)))
            .ToList();

        // Legacy populate(budget → client): one query per collection for the whole list. Measured against $lookup
        // (PLAN.md §10 Phase 6 performance check): a list repeats few budgets and clients many times, and $lookup sends a
        // copy of each with every job (billed list: 76 ms instead of 47 ms).
        var budgetIds = sorted.Select(j => j.BudgetId).OfType<string>().Distinct(StringComparer.Ordinal).Select(ObjectId.Parse).ToList();
        var budgets = budgetIds.Count == 0
            ? []
            : (await _budgets.Find(Builders<BudgetDocument>.Filter.In(b => b.Id, budgetIds)).ToListAsync(cancellationToken))
                .ToDictionary(b => b.Id.ToString(), MongoBudgetRepository.ToDomain, StringComparer.Ordinal);
        var clientIds = budgets.Values.Select(b => b.ClientId).OfType<string>().Distinct(StringComparer.Ordinal).Select(ObjectId.Parse).ToList();
        var clients = clientIds.Count == 0
            ? []
            : (await _entities.Find(Builders<BusinessEntityDocument>.Filter.In(e => e.Id, clientIds)).ToListAsync(cancellationToken))
                .ToDictionary(e => e.Id.ToString(), MongoEntityRepository.ToDomain, StringComparer.Ordinal);

        return [.. sorted.Select(job => job.BudgetId is { } budgetId && budgets.TryGetValue(budgetId, out var budget)
            ? new PopulatedJob(job, new BudgetDetails(budget, budget.ClientId is { } clientId ? clients.GetValueOrDefault(clientId) : null, null), JobPopulation.BudgetAndClient)
            : new PopulatedJob(job, null, JobPopulation.BudgetAndClient))];
    }

    public async Task<IReadOnlyList<int>> CountAsync(IReadOnlyList<JobFilter> filters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filters);
        if (filters.Count == 0)
        {
            return [];
        }

        // one $facet over the jobs, a $match + $count per filter (the same filters countDocuments would send; $count
        // gives no document for 0)
        var facets = new BsonDocument();
        for (var i = 0; i < filters.Count; i++)
        {
            facets.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new BsonArray { new BsonDocument("$match", Filter(filters[i])), new BsonDocument("$count", "n") });
        }

        var result = await _raw.Aggregate<BsonDocument>(new[] { new BsonDocument("$facet", facets) }, cancellationToken: cancellationToken)
            .FirstAsync(cancellationToken);
        return [.. facets.Names.Select(name => result[name].AsBsonArray is [BsonDocument counted, ..] ? counted["n"].ToInt32() : 0)];
    }

    public async Task<ValidTryCounters> CountValidTryOnFirstTestAsync(long fromTime, long toTime, CancellationToken cancellationToken)
    {
        // Legacy: three Job.find({ state: { $in }, startDate: { $gte, $lte }, "assemblyStatistic.validTryOnFirstTest": "n" })
        // .countDocuments(), the range being D10's [from, to) here.
        var counts = new int[3];
        for (var i = 0; i < counts.Length; i++)
        {
            var filter = new BsonDocument
            {
                { "state", new BsonDocument("$in", new BsonArray { JobStates.ForInvoicing, JobStates.Billed }) },
                { "startDate", new BsonDocument { { "$gte", new BsonDateTime(fromTime) }, { "$lt", new BsonDateTime(toTime) } } },
                { "assemblyStatistic.validTryOnFirstTest", (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) },
            };
            counts[i] = (int)await _raw.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        }

        return new ValidTryCounters(counts[0], counts[1], counts[2]);
    }

    public Task<IReadOnlyList<int>> CountStartedByIntervalAsync(IReadOnlyList<DateTime> boundaries, CancellationToken cancellationToken) =>
        IntervalCounts.CountAsync(_raw, new BsonDocument(), "startDate", boundaries, cancellationToken);

    public Task<IReadOnlyDictionary<string, int>> CountStartedByClientAsync(DateTime fromTime, DateTime toTime, CancellationToken cancellationToken) =>
        // The year's jobs, each with its budget's client only ($lookup on budgets' _id), counted by that client.
        IntervalCounts.CountByIdAsync(_raw,
        [
            new BsonDocument("$match", new BsonDocument("startDate", IntervalCounts.Range(fromTime, toTime))),
            new BsonDocument("$lookup", new BsonDocument
            {
                { "from", MongoCollectionNames.Budgets },
                { "localField", "budget" },
                { "foreignField", "_id" },
                { "pipeline", new BsonArray { new BsonDocument("$project", new BsonDocument("client", 1)) } },
                { "as", BudgetField },
            }),
            new BsonDocument("$unwind", "$" + BudgetField),
            IntervalCounts.GroupCount("$" + BudgetField + ".client"),
        ], cancellationToken);

    public async Task<PopulatedJob?> FindByBudgetNumberAsync(string budgetNumber, CancellationToken cancellationToken)
    {
        // Legacy: Job.find().populate("budget") (every job and its budget) and the first job (natural order) whose budget
        // has the number. Here: the budgets of the number (the revisions), then the first job of one of them, populated
        // with the budget already read. Two commands; starting from the jobs with a $lookup would look up a budget for
        // every job until one matches.
        var budgets = await _budgets.Find(Builders<BudgetDocument>.Filter.Eq(b => b.BudgetNumber, budgetNumber)).ToListAsync(cancellationToken);
        if (budgets.Count == 0)
        {
            return null;
        }

        var found = await _raw.Find(Builders<BsonDocument>.Filter.In("budget", budgets.Select(b => b.Id))).Limit(1).FirstOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return null;
        }

        var job = ToDomain(Hydrate(found));
        var budget = budgets.First(b => b.Id.ToString() == job.BudgetId);
        return new PopulatedJob(job, new BudgetDetails(MongoBudgetRepository.ToDomain(budget), null, null), JobPopulation.Budget);
    }

    public async Task<JobForLabels?> FindForLabelsAsync(string budgetId, CancellationToken cancellationToken)
    {
        var found = await _raw.Find(new BsonDocument("budget", ObjectId.Parse(budgetId)))
            .Project(Builders<BsonDocument>.Projection.Include("_id").Include("startDate")).Limit(1).FirstOrDefaultAsync(cancellationToken);
        return found is null ? null : new JobForLabels(found["_id"].ToString()!, StoredDate(found, "startDate"));
    }

    public async Task<string?> FindIdByBudgetIdAsync(string budgetId, CancellationToken cancellationToken)
    {
        var found = await _raw.Find(new BsonDocument("budget", ObjectId.Parse(budgetId)))
            .Project(Builders<BsonDocument>.Projection.Include("_id")).Limit(1).FirstOrDefaultAsync(cancellationToken);
        return found?["_id"].ToString();
    }

    public async Task<PopulatedJob> SaveAsync(PopulatedJob read, IReadOnlyList<JobAssignment> assignments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(assignments);
        var filter = new BsonDocument("_id", ObjectId.Parse(read.Job.Id));
        var stored = await _raw.Find(filter).Limit(1).FirstOrDefaultAsync(cancellationToken);
        if (stored is null)
        {
            return read; // deleted meanwhile: Mongoose's save would match nothing either
        }

        // Mongoose's document after the assignments: the stored fields with the schema defaults (applied on read),
        // then each assignment (undefined removes the field, so an unset default is not answered).
        var answered = Hydrated(stored);
        var bson = assignments.Select(a => (a.Path, Value: ToBson(a.Value))).ToList();
        foreach (var (path, value) in bson)
        {
            if (value is null)
            {
                MongooseSave.Remove(answered, path);
            }
            else
            {
                MongooseSave.Set(answered, path, value);
            }
        }

        var written = stored.DeepClone().AsBsonDocument;
        var update = MongooseSave.Update(written, bson, UpdateDefaults);
        if (update is not null)
        {
            await _raw.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
            answered["__v"] = written.TryGetValue("__v", out var version) ? version : 0;
        }

        return read with { Job = ToDomain(answered) };
    }

    private static BsonDocument Filter(JobFilter filter)
    {
        var result = new BsonDocument();
        if (filter.States is { } states)
        {
            result.Add("state", new BsonDocument("$in", new BsonArray(states)));
        }

        if (filter.Excluded is { } excluded)
        {
            result.Add(filter.States is null ? "state" : "$and", filter.States is null
                ? new BsonDocument("$nin", new BsonArray(excluded))
                : new BsonArray { new BsonDocument("state", new BsonDocument("$nin", new BsonArray(excluded))) });
        }

        return result;
    }

    /// <summary>
    /// Legacy <c>populate</c> of one job as <c>$lookup</c> stages: the job's budget by <c>_id</c>, then the budget's
    /// client and/or author as asked (the author without its password hash). Flat stages with
    /// <c>localField</c>/<c>foreignField</c> only (a sub-pipeline per budget measured slower).
    /// </summary>
    private static BsonDocument[] Pipeline(BsonDocument match, JobPopulation populate, int limit)
    {
        var stages = new List<BsonDocument> { new("$match", match), new("$limit", limit) };
        stages.Add(LookupStage(MongoCollectionNames.Budgets, "budget", BudgetField));
        if (populate != JobPopulation.Budget)
        {
            stages.Add(LookupStage(MongoCollectionNames.Entities, BudgetField + ".client", ClientField));
        }

        if (populate == JobPopulation.BudgetClientAndAuthor)
        {
            stages.Add(LookupStage(MongoCollectionNames.Users, BudgetField + ".madeBy", AuthorField));
            stages.Add(new BsonDocument("$unset", AuthorField + ".password"));
        }

        return [.. stages];

        static BsonDocument LookupStage(string from, string localField, string into) =>
            new("$lookup", new BsonDocument { { "from", from }, { "localField", localField }, { "foreignField", "_id" }, { "as", into } });
    }

    /// <summary>
    /// A job as <see cref="Pipeline"/> gives it → the populated job: the budget <c>null</c> when gone (or when the job's
    /// <c>budget</c> is not an id), its client and author <c>null</c> when not asked or gone.
    /// </summary>
    private static PopulatedJob Populated(BsonDocument found, JobPopulation populate)
    {
        var budget = First(found, BudgetField);
        var client = First(found, ClientField) is { } entity ? MongoEntityRepository.ToDomain(BsonSerializer.Deserialize<BusinessEntityDocument>(entity)) : null;
        var author = First(found, AuthorField) is { } user ? Author(BsonSerializer.Deserialize<UserDocument>(user)) : null;
        var job = ToDomain(Hydrate(found));
        return job.BudgetId is null || budget is null
            ? new PopulatedJob(job, null, populate)
            : new PopulatedJob(job, new BudgetDetails(MongoBudgetRepository.ToDomain(BsonSerializer.Deserialize<BudgetDocument>(budget)), client, author), populate);

        // a lookup's result, removed from the job: [] when nothing matched (a budget is unique by _id)
        static BsonDocument? First(BsonDocument job, string field)
        {
            if (!job.TryGetValue(field, out var value))
            {
                return null;
            }

            job.Remove(field);
            return value.AsBsonArray.Count > 0 ? value.AsBsonArray[0].AsBsonDocument : null;
        }
    }

    private static BudgetAuthor Author(UserDocument user) =>
        new(user.Id.ToString(), user.Name, user.Email, user.Roles, user.FieldOfCompetencies, user.Version);

    /// <summary>A copy of a stored job with the schema defaults Mongoose applies on read (missing top-level fields only).</summary>
    private static BsonDocument Hydrated(BsonDocument stored) => Hydrate(stored.DeepClone().AsBsonDocument);

    /// <summary><see cref="Hydrated"/> in place, for a document read only to be answered.</summary>
    private static BsonDocument Hydrate(BsonDocument document)
    {
        foreach (var (field, value) in SchemaDefaults)
        {
            if (!document.Contains(field))
            {
                document[field] = value.DeepClone();
            }
        }

        // the statistics' own default (numberOfHoursUsed: 0), applied by Mongoose on read; a request that removes it
        // leaves it out of the answer, as legacy
        foreach (var statistic in StatisticFields)
        {
            if (document.TryGetValue(statistic, out var sub) && sub.IsBsonDocument && !sub.AsBsonDocument.Contains("numberOfHoursUsed"))
            {
                sub.AsBsonDocument["numberOfHoursUsed"] = 0;
            }
        }

        return document;
    }

    /// <summary>An assigned value as the legacy driver stores it (C# <c>null</c> = <c>undefined</c>, removed by the save).</summary>
    private static BsonValue? ToBson(StoredValue value) => value switch
    {
        StoredValue.UndefinedValue => null,
        StoredValue.NullValue => BsonNull.Value,
        StoredValue.NewIdValue => ObjectId.GenerateNewId(),
        StoredValue.ObjectIdValue id => ObjectId.Parse(id.Hex),
        StoredValue.NumberValue number => JsNumberSerializer.ToBsonValue(number.Value),
        StoredValue.TextValue text => text.Value,
        StoredValue.BooleanValue flag => flag.Value,
        StoredValue.DateValue date => new BsonDateTime(DateTime.SpecifyKind(date.Value, DateTimeKind.Utc)),
        StoredValue.TextsValue texts => new BsonArray(texts.Values.Select(t => t is null ? BsonNull.Value : (BsonValue)t)),
        StoredValue.DocumentValue document => new BsonDocument(document.Fields
            .Select(f => (f.Key, Value: ToBson(f.Value)))
            .Where(f => f.Value is not null)
            .Select(f => new BsonElement(f.Key, f.Value))),
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
    };

    /// <summary>A job document (as read, defaults applied) → the domain job; a missing field stays missing.</summary>
    internal static Job ToDomain(BsonDocument d) => new(
        d["_id"].ToString()!,
        StoredNumber(d, "invoicedPercent"),
        Number(d, "finalPrice", 1),
        Text(d, "state") ?? JobStates.Development,
        Text(d, "orderIdentification") ?? "Por preencher",
        !d.TryGetValue("isOfficialOrderIdentification", out var official) ? Stored<bool>.Missing
            : official.IsBoolean ? Stored<bool>.Of(official.AsBoolean) : Stored<bool>.Null,
        StoredNumber(d, "components"),
        StoredNumber(d, "automation"),
        StoredNumber(d, "materials"),
        StoredNumber(d, "others"),
        StoredNumber(d, "costNonQuality"),
        d.TryGetValue("commentType", out var types) && types.IsBsonArray ? [.. types.AsBsonArray.Select(t => t.IsString ? t.AsString : null)] : [],
        d.TryGetValue("budget", out var budget) && budget.IsObjectId ? budget.AsObjectId.ToString() : null,
        Text(d, "createdBy"),
        Date(d, "dueDate"),
        Date(d, "startDate"),
        Sub(d, "devStatistic") is { } dev ? Hours(dev) : null,
        Sub(d, "machiningStatistic") is { } m
            ? new JobMachiningStatistic(Hours(m), Check(m, "verificationAndShapeControl"), Check(m, "dimensionalVerificationAndControl"),
                Check(m, "analysisOfTheDegreeOfFinish"), Text(m, "validatedBy"))
            : null,
        Sub(d, "assemblyStatistic") is { } a
            ? new JobAssemblyStatistic(Hours(a), Check(a, "pneumaticCircuits"), Check(a, "electricalBoardsAndCircuits"), Check(a, "kinematics"),
                Check(a, "programmingFeaturesPLC"), Check(a, "operator_equipmentSafetyConditions"), Check(a, "visualInspection"),
                Text(a, "validTryOnFirstTest") ?? QuestionResponses.DefaultFirstTestTry, Text(a, "validatedBy"))
            : null,
        Text(d, "priority"),
        d.TryGetValue("__v", out var version) && version.IsNumeric ? version.ToInt32() : 0)
    {
        Comments = d.TryGetValue("comments", out var comments) ? (comments.IsString ? Stored<string>.Of(comments.AsString) : Stored<string>.Null) : Stored<string>.Missing,
        StatisticsDates = Sub(d, "jobStatisticsDates") is { } dates
            ? new JobStatisticsDates(SubId(dates), StoredDate(dates, "devEndedInDate"), StoredDate(dates, "onApprovalEndedInDate"),
                StoredDate(dates, "approvedEndedInDate"), StoredDate(dates, "machiningEndedInDate"), StoredDate(dates, "assemblyEndedInDate"),
                StoredDate(dates, "forInvoicingEndedInDate"))
            : null,
        DeliveryDate = StoredDate(d, "deliveryDate"),
        InvoicedBy = Text(d, "invoicedBy"),
        Extra = [.. d.Where(e => !KnownFields.Contains(e.Name)).Select(e => new KeyValuePair<string, object?>(e.Name, Plain(e.Value)))],
    };

    private static JobHours Hours(BsonDocument s) =>
        new(StoredNumber(s, "numberOfHoursUsed"), Number(s, "budgetedHours", 0), Number(s, "deviation", 0), SubId(s));

    private static string Check(BsonDocument s, string field) => Text(s, field) ?? QuestionResponses.NotApplicable;

    private static BsonDocument? Sub(BsonDocument d, string field) =>
        d.TryGetValue(field, out var value) && value.IsBsonDocument ? value.AsBsonDocument : null;

    /// <summary>A sub-document's <c>_id</c>; Mongoose gives one that lacks it a new id on read.</summary>
    private static string SubId(BsonDocument s) => s.TryGetValue("_id", out var id) ? id.ToString()! : ObjectId.GenerateNewId().ToString();

    private static string? Text(BsonDocument d, string field) => d.TryGetValue(field, out var value) && value.IsString ? value.AsString : null;

    private static double Number(BsonDocument d, string field, double fallback) =>
        d.TryGetValue(field, out var value) && value.IsNumeric ? value.ToDouble() : fallback;

    private static Stored<double> StoredNumber(BsonDocument d, string field) =>
        !d.TryGetValue(field, out var value) ? Stored<double>.Missing : value.IsNumeric ? Stored<double>.Of(value.ToDouble()) : Stored<double>.Null;

    private static DateTime? Date(BsonDocument d, string field) =>
        d.TryGetValue(field, out var value) && value.IsBsonDateTime ? ToUtc(value.AsBsonDateTime) : null;

    private static Stored<DateTime> StoredDate(BsonDocument d, string field) =>
        !d.TryGetValue(field, out var value) ? Stored<DateTime>.Missing : value.IsBsonDateTime ? Stored<DateTime>.Of(ToUtc(value.AsBsonDateTime)) : Stored<DateTime>.Null;

    /// <summary>A BSON date as UTC (also before 1970 and in the year 0022, §4.5 item 5).</summary>
    private static DateTime ToUtc(BsonDateTime date) => DateTime.UnixEpoch.AddMilliseconds(date.MillisecondsSinceEpoch);

    /// <summary>An unknown field's value as a JSON value (booleans, numbers, texts, dates; anything else its text).</summary>
    private static object? Plain(BsonValue value) => value.BsonType switch
    {
        BsonType.Null => null,
        BsonType.Boolean => value.AsBoolean,
        BsonType.Int32 or BsonType.Int64 or BsonType.Double => value.ToDouble(),
        BsonType.String => value.AsString,
        BsonType.DateTime => ToUtc(value.AsBsonDateTime),
        BsonType.ObjectId => value.AsObjectId.ToString(),
        _ => value.ToString(),
    };
}
