using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dib4t.Tests.Common.Logging;

/// <summary>
/// "Never logged" (PLAN.md §3.3, §11; security review §10 Phase 6): finds secrets in the log store, by their shape
/// (any JWT, any bcrypt hash) and by value (passwords, keys, tokens the caller knows). Every text column is
/// searched: message, exception, properties, source and user. A finding names the row and the kind of secret, and
/// shows only the first characters of the value.
/// </summary>
public static partial class LogStoreSecretScan
{
    /// <summary>Secrets a test passes by value shorter than this are refused: they would match ordinary text.</summary>
    public const int MinimumLiteralLength = 8;

    private static readonly JsonSerializerOptions RelaxedJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static async Task<IReadOnlyList<string>> FindAsync(
        string logStorePath, IEnumerable<string> literals, CancellationToken cancellationToken = default) =>
        Find(await LogStoreFile.ReadAsync(logStorePath, cancellationToken), literals);

    public static IReadOnlyList<string> Find(IEnumerable<LogRow> rows, IEnumerable<string> literals)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(literals);
        var values = literals.Where(l => !string.IsNullOrEmpty(l)).Distinct(StringComparer.Ordinal).ToList();
        if (values.FirstOrDefault(l => l.Length < MinimumLiteralLength) is { } tooShort)
        {
            throw new ArgumentException($"secret '{tooShort}' is too short to search for", nameof(literals));
        }

        // The properties column is JSON: a value with quotes, backslashes or non-ASCII text may be stored escaped.
        var searched = values
            .SelectMany(l => new[] { l, JsonSerializer.Serialize(l)[1..^1], JsonSerializer.Serialize(l, RelaxedJson)[1..^1] })
            .Distinct(StringComparer.Ordinal).ToList();
        var findings = new List<string>();
        foreach (var row in rows)
        {
            foreach (var (column, text) in Columns(row))
            {
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var where = $"log row {row.Id} ({row.Category}, {column})";
                findings.AddRange(Jwt().Matches(text).Select(m => $"{where}: a JWT {Shown(m.Value)}"));
                findings.AddRange(Bcrypt().Matches(text).Select(m => $"{where}: a bcrypt hash {Shown(m.Value)}"));
                findings.AddRange(searched.Where(l => text.Contains(l, StringComparison.Ordinal)).Select(l => $"{where}: the secret {Shown(l)}"));
            }
        }

        return findings;
    }

    private static IEnumerable<(string Column, string? Text)> Columns(LogRow row) =>
    [
        ("message", row.Message),
        ("exception", row.Exception),
        ("properties", row.PropertiesJson),
        ("source", row.SourceContext),
        ("user", row.UserName),
    ];

    private static string Shown(string value) => $"'{value[..Math.Min(6, value.Length)]}…'";

    /// <summary>Header and payload are base64url JSON objects, so both start with <c>eyJ</c> (<c>{"</c>).</summary>
    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*")]
    private static partial Regex Jwt();

    /// <summary><c>$2a$10$</c> + 22 characters of salt + 31 of hash (bcrypt's base64 alphabet).</summary>
    [GeneratedRegex(@"\$2[abxy]?\$\d{2}\$[./A-Za-z0-9]{53}")]
    private static partial Regex Bcrypt();
}
