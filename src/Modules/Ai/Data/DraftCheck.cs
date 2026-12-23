using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TriageHub.Modules.Ai.Data;

/// <summary>
/// The gateway's check of a drafted query (ADR 0032): the SQL guard, then two rules about the question. A masked
/// identifier must not come back in the SQL (the gateway would unmask it), and a text value must not copy a word of the
/// question the prompt does not know, because a name typed without a title is not masked. So the stored SQL holds no
/// name. The repair turn is told only <see cref="Code"/>.
/// </summary>
internal sealed partial class DraftCheck(string question, string promptText)
{
    public const string Placeholder = "placeholder";
    public const string QuestionText = "question_text";

    private readonly HashSet<string> _typed = [.. Words(question).Except(Words(promptText))];

    /// <summary>The code of the last answer checked; null when it had no query.</summary>
    public string? Code { get; private set; }

    public IReadOnlyList<string> Problems(JsonObject answer)
    {
        Code = answer["kind"]!.GetValue<string>() == "sql" ? CodeFor(answer["sql"]!.GetValue<string>()) : null;
        return Code is null or "allowed" ? [] : [$"the query was blocked with code {Code}"];
    }

    private string CodeFor(string sql)
    {
        var check = SqlGuard.Check(sql);
        return !check.Allowed ? check.Code
            : PlaceholderShape().IsMatch(sql) ? Placeholder
            : Literal().Matches(sql).SelectMany(m => Words(m.Value)).Any(_typed.Contains) ? QuestionText
            : check.Code;
    }

    private static IEnumerable<string> Words(string text) => Word().Matches(text).Select(m => m.Value.ToLowerInvariant());

    // A run of 5 or more digits is an id or a phone, not a week, a year or a time.
    [GeneratedRegex(@"[\p{L}\p{M}]+|\d{5,}")]
    private static partial Regex Word();

    [GeneratedRegex("'(?:[^']|'')*'")]
    private static partial Regex Literal();

    [GeneratedRegex(@"\[[A-Z]+_\d+\]", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceholderShape();
}
