using MongoDB.Bson;
using MongoDB.Driver;

namespace Dib4t.Infrastructure.Mongo.Repositories;

/// <summary>Counts of documents by date interval in one command (the dashboard's monthly line chart).</summary>
internal static class IntervalCounts
{
    /// <summary>
    /// The documents of <paramref name="match"/> whose <paramref name="field"/> is a date in each
    /// <c>[boundaries[i], boundaries[i + 1])</c>: a <c>$match</c> on the whole range, then a <c>$bucket</c> (it gives no
    /// document for an empty interval: 0).
    /// </summary>
    public static async Task<IReadOnlyList<int>> CountAsync(
        IMongoCollection<BsonDocument> collection, BsonDocument match, string field, IReadOnlyList<DateTime> boundaries, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(boundaries.Count, 2);
        var dates = new BsonArray(boundaries.Select(b => new BsonDateTime(DateTime.SpecifyKind(b, DateTimeKind.Utc))));
        var filter = new BsonDocument(match) { { field, new BsonDocument { { "$gte", dates[0] }, { "$lt", dates[^1] } } } };
        var pipeline = new[]
        {
            new BsonDocument("$match", filter),
            new BsonDocument("$bucket", new BsonDocument
            {
                { "groupBy", "$" + field },
                { "boundaries", dates },
                { "output", new BsonDocument("n", new BsonDocument("$sum", 1)) },
            }),
        };

        var buckets = await collection.Aggregate<BsonDocument>(pipeline, cancellationToken: cancellationToken).ToListAsync(cancellationToken);
        var counts = new int[boundaries.Count - 1];
        foreach (var bucket in buckets)
        {
            var index = dates.IndexOf(bucket["_id"]);
            if (index >= 0 && index < counts.Length)
            {
                counts[index] = bucket["n"].ToInt32();
            }
        }

        return counts;
    }
}
