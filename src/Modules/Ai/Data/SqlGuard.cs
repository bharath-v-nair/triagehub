using System.Globalization;

namespace TriageHub.Modules.Ai.Data;

/// <param name="Sql">The query without its trailing semicolon; what runs, inside <see cref="SqlGuard.Wrap"/>.</param>
/// <param name="Views">The allow-listed views it reads, schema-qualified and sorted.</param>
/// <param name="Detail">A server-written reason for the screen (the offending word, never a guess at intent).</param>
internal sealed record SqlCheck(bool Allowed, string Code, string? Detail, string Sql, IReadOnlyList<string> Views)
{
    /// <summary>The outer query has an order by; without one, rows come in no fixed order and the screen says so.</summary>
    public bool Ordered { get; init; }
}

/// <summary>
/// The data assistant's deterministic gate (ADR 0032): one SELECT (or WITH … SELECT) over the allow-listed de-identified
/// views in schema <c>analytics</c>, with only listed functions and casts, no comments, no second statement, and a
/// <c>count(…) as patients</c> column whenever it reads visits, so small cells can be hidden. Anything it does not
/// understand is blocked: the guard fails closed. The database role, read-only transaction and timeout stand behind it.
/// </summary>
internal static class SqlGuard
{
    public const int MaxLength = 2000;
    public const string Schema = "analytics";

    /// <summary>The de-identified views; the only relations a query may name.</summary>
    public static readonly IReadOnlySet<string> AllowedViews = new HashSet<string>(StringComparer.Ordinal) { "visit", "incident", "protocol_question" };

    /// <summary>The view whose rows are patients: a query over it must count them as <c>patients</c>.</summary>
    public const string PatientView = "visit";

    private static readonly HashSet<string> Functions = new(StringComparer.Ordinal)
    {
        "count", "sum", "avg", "min", "max", "round", "percentile_cont", "percentile_disc", "mode", "coalesce", "nullif",
        "date_trunc", "extract", "date_part", "greatest", "least", "abs", "floor", "ceil", "ceiling", "stddev", "stddev_samp",
        "bool_or", "bool_and",
    };

    // Words that may stand before "(" without being a function call.
    private static readonly HashSet<string> BeforeParen = new(StringComparer.Ordinal)
    {
        "in", "filter", "over", "group", "as", "and", "or", "not", "when", "then", "else", "exists", "from", "join", "on",
        "where", "by", "select", "distinct", "having", "any", "all", "between", "is", "like", "ilike", "using", "union",
        "except", "intersect",
    };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "insert", "update", "delete", "merge", "drop", "create", "alter", "truncate", "grant", "revoke", "copy", "call", "do",
        "execute", "set", "reset", "lock", "vacuum", "analyze", "analyse", "into", "for", "listen", "notify", "unlisten",
        "prepare", "deallocate", "discard", "load", "security", "returning", "comment", "cluster", "reindex", "refresh",
        "checkpoint", "explain", "show", "begin", "commit", "rollback", "savepoint", "release", "import", "table", "recursive",
        "lateral", "tablesample", "only", "values", "current_user", "session_user", "current_role", "user", "system_user",
        "current_schema", "current_catalog", "window",
    };

    // Catalogs and the object-id types that turn a string into a catalog lookup ('pg_authid'::regclass).
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "information_schema", "regclass", "regproc", "regprocedure", "regoper", "regoperator", "regtype", "regrole",
        "regnamespace", "regconfig", "regdictionary", "regcollation", "oid",
    };

    // Words a plain string literal may follow ('Green' after "=" needs no entry: it is not a word).
    private static readonly HashSet<string> BeforeLiteral = new(StringComparer.Ordinal)
    {
        "select", "like", "ilike", "then", "else", "when", "case", "and", "or", "not", "in", "between", "is", "from",
        "where", "on", "having", "by", "distinct", "any", "all",
    };

    private static readonly HashSet<string> Casts = new(StringComparer.Ordinal) { "numeric", "date", "interval", "timestamp", "timestamptz", "time" };

    // Words after which a column is used as a value; after any other word it would be a new name for something else.
    private static readonly HashSet<string> BeforeValue = new(StringComparer.Ordinal)
    {
        "select", "by", "distinct", "when", "then", "else", "and", "or", "not", "where", "having", "between", "case", "on",
    };

    // Clauses that end a FROM list in the same query.
    private static readonly HashSet<string> EndFrom = new(StringComparer.Ordinal)
    {
        "where", "group", "having", "order", "limit", "offset", "union", "intersect", "except", "window", "fetch",
    };

    // Other words of an allowed query; with the lists above, what IsSyntax knows.
    private static readonly HashSet<string> OtherSyntax = new(StringComparer.Ordinal)
    {
        "with", "case", "end", "order", "asc", "desc", "nulls", "first", "last", "within", "partition", "rows", "true", "false",
        "null", "left", "right", "inner", "outer", "full", "cross", "row", "next", "ties", "epoch",
    };

    // PostgreSQL takes a reserved word as a label after "as" or a dot ("1 as distinct from t" selects from t). The guard
    // reads these words as syntax, so as a name they are blocked.
    private static readonly HashSet<string> NeverNames = new(StringComparer.Ordinal)
    {
        "is", "not", "distinct", "from", "select", "with", "join", "on", "using", "as", "by", "in", "exists", "filter", "within",
        "over", "where", "group", "having", "order", "limit", "offset", "union", "intersect", "except", "window", "fetch",
    };

    /// <summary>A word of the SQL language the guard allows, not a name someone chose.</summary>
    public static bool IsSyntax(string word) =>
        BeforeParen.Contains(word) || EndFrom.Contains(word) || BeforeLiteral.Contains(word) || Functions.Contains(word)
        || Casts.Contains(word) || OtherSyntax.Contains(word);

    /// <param name="weeklyReport">The server's own fixed SQL (PilotReport), which picks the live shifts with a subquery over
    /// visit. In a drafted query that would answer yes or no about one patient.</param>
    public static SqlCheck Check(string? sql, bool weeklyReport = false)
    {
        var text = (sql ?? "").Trim();
        if (text.EndsWith(';'))
        {
            text = text[..^1].TrimEnd();
        }

        if (text.Length == 0)
        {
            return Block("empty", null, text);
        }

        if (text.Length > MaxLength)
        {
            return Block("too_long", $"over {MaxLength} characters", text);
        }

        var (tokens, lexError) = Lex(text);
        if (tokens is null)
        {
            return Block(lexError!, null, text);
        }

        var depth = 0;
        foreach (var t in tokens)
        {
            depth += t.Is("(") ? 1 : t.Is(")") ? -1 : 0;
            if (depth < 0)
            {
                return Block("unbalanced", null, text);
            }
        }

        if (depth != 0)
        {
            return Block("unbalanced", null, text);
        }

        if (!tokens[0].Word || tokens[0].Text is not ("select" or "with"))
        {
            return Block("not_select", tokens[0].Text, text);
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Is("::") && (i + 1 >= tokens.Count || !Casts.Contains(tokens[i + 1].Text)))
            {
                return Block("forbidden_cast", i + 1 < tokens.Count ? tokens[i + 1].Text : null, text);
            }
        }

        if (tokens.Where(t => t.Word && (t.Text.StartsWith("pg_", StringComparison.Ordinal) || Names.Contains(t.Text))).Select(t => t.Text).FirstOrDefault() is { } name)
        {
            return Block("forbidden_name", name, text);
        }

        if (tokens.Where(t => t.Word && Keywords.Contains(t.Text)).Select(t => t.Text).FirstOrDefault() is { } keyword)
        {
            return Block("forbidden_keyword", keyword, text);
        }

        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            // A typed literal (text 'x', regclass 'x') is a cast too.
            if (tokens[i].Word && tokens[i + 1].Text.StartsWith('\'') && !Casts.Contains(tokens[i].Text) && !BeforeLiteral.Contains(tokens[i].Text))
            {
                return Block("forbidden_cast", tokens[i].Text, text);
            }
        }

        for (var i = 1; i < tokens.Count; i++)
        {
            if (tokens[i].Word && NeverNames.Contains(tokens[i].Text) && (tokens[i - 1].Is(".") || tokens[i - 1] is { Word: true, Text: "as" }))
            {
                return Block("forbidden_name", tokens[i].Text, text);
            }
        }

        var views = new SortedSet<string>(StringComparer.Ordinal);
        var ctes = Ctes(tokens);
        if (ctes.FirstOrDefault(AllowedViews.Contains) is { } hidden)
        {
            return Block("forbidden_name", hidden, text); // PostgreSQL would read this one, not the view
        }

        var shape = new Shape();
        if (Relations(tokens, ctes, views, shape) is { } relation)
        {
            return Block("forbidden_relation", relation, text);
        }

        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].Word && tokens[i + 1].Is("(")
                && (i > 0 && tokens[i - 1].Is(".") || !BeforeParen.Contains(tokens[i].Text) && !Functions.Contains(tokens[i].Text)))
            {
                return Block("forbidden_function", tokens[i].Text, text);
            }
        }

        if (views.Count == 0)
        {
            return Block("no_view", "a query reads one of the views", text);
        }

        if (views.Contains($"{Schema}.{PatientView}"))
        {
            // One count(*) per patient row: a set operation can add rows with no count, and a join or a second FROM
            // item can multiply one patient's row into five.
            if (!CountsPatients(tokens) || tokens.Any(t => t.Word && t.Text is "union" or "intersect" or "except"))
            {
                return Block("patients_count_required", "count(*) as patients", text);
            }

            if (shape.SeveralItems)
            {
                return Block("visit_join", "one view per query when it reads visits", text);
            }

            if (!shape.CountsVisits && !weeklyReport)
            {
                return Block("patients_source", "patients are counted from visit; a subquery after in or exists reads the other views", text);
            }

            if (OnePatientsValue(tokens) is { } value)
            {
                return Block("one_patients_value", value, text);
            }

            // A subquery used as a value can be one patient's row, and the outer count says nothing about it.
            if (shape.ScalarSubquery)
            {
                return Block("scalar_subquery", "a subquery as a value", text);
            }

            if (shape.NamesColumns)
            {
                return Block("column_names", "names for the columns of a source", text);
            }
        }

        return new(true, "allowed", null, text, [.. views]) { Ordered = OrdersRows(tokens) };
    }

    /// <summary>The query as it runs: inside a forced limit, one row over so the screen can say "first N rows".</summary>
    public static string Wrap(SqlCheck check, int limit) => check.Allowed
        ? string.Create(CultureInfo.InvariantCulture, $"select * from ({check.Sql}) as q limit {limit + 1}")
        : throw new InvalidOperationException("A blocked query never runs.");

    private static SqlCheck Block(string code, string? detail, string sql) => new(false, code, detail, sql, []);

    // min, max, mode and the percentiles return one row's own value: over visits only a triage time may come out that way,
    // never a whole row or fields packed into a number. A window reads other groups, so it gives back a hidden one.
    private static string? OnePatientsValue(List<Token> tokens)
    {
        const string Minutes = "triage_minutes";
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t is { Word: true, Text: "over" } || t.Is(".") && i > 0 && tokens[i - 1].Is(")"))
            {
                return t.Text;
            }

            // The name stays the view's own column: it is only used, never given ("… as triage_minutes", "…::numeric triage_minutes").
            if (t.Word && t.Text == Minutes && !(tokens[i - 1].Word ? BeforeValue.Contains(tokens[i - 1].Text) : "(,.+-*/%<>=".Contains(tokens[i - 1].Text, StringComparison.Ordinal)))
            {
                return Minutes;
            }

            if (!t.Word || i + 1 >= tokens.Count || !tokens[i + 1].Is("("))
            {
                continue;
            }

            var argument = t.Text switch
            {
                "min" or "max" => i + 2,
                "mode" or "percentile_cont" or "percentile_disc" => Close(tokens, i + 1) + 6, // … ) within group ( order by
                _ => -1,
            };
            if (argument < 0)
            {
                continue;
            }

            if (argument + 1 < tokens.Count && tokens[argument].Word && tokens[argument + 1].Is("."))
            {
                argument += 2;
            }

            var after = argument + 1 < tokens.Count && tokens[argument + 1].Text is "asc" or "desc" ? argument + 2 : argument + 1;
            if (after >= tokens.Count || tokens[argument].Text != Minutes || !tokens[after].Is(")"))
            {
                return t.Text;
            }
        }

        return null;
    }

    private static int Close(List<Token> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            depth += tokens[i].Is("(") ? 1 : tokens[i].Is(")") ? -1 : 0;
            if (depth == 0)
            {
                return i;
            }
        }

        return tokens.Count;
    }

    // Walks FROM and JOIN targets per query level; returns the first name that is not an allowed view or a CTE.
    // CTE names: only "with name as (…)" and ", name as (…)" at the top of the WITH list.
    private static HashSet<string> Ctes(List<Token> tokens)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var i = 1;
        while (tokens[0].Text == "with" && i + 2 < tokens.Count && tokens[i].Word && tokens[i + 1].Text == "as" && tokens[i + 2].Is("("))
        {
            names.Add(tokens[i].Text);
            var depth = 0;
            var j = i + 2;
            do
            {
                depth += tokens[j].Is("(") ? 1 : tokens[j].Is(")") ? -1 : 0;
                j++;
            }
            while (depth > 0 && j < tokens.Count);

            if (j >= tokens.Count || !tokens[j].Is(","))
            {
                break;
            }

            i = j + 1;
        }

        return names;
    }

    private static string? Relations(List<Token> tokens, HashSet<string> ctes, SortedSet<string> views, Shape shape)
    {
        var frames = new Stack<Frame>();
        frames.Push(new Frame(true, false));
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var frame = frames.Peek();
            if (t.Is("("))
            {
                var query = i + 1 < tokens.Count && tokens[i + 1].Text is "select" or "with";
                if (frame.State == FromState.Expect && !query)
                {
                    return "(";
                }

                // A subquery stands after "from" (a real one: not "extract(… from (" or "is distinct from ("), "in" or "exists", or is a CTE.
                var condition = i > 0 && tokens[i - 1] is { Word: true, Text: "in" or "exists" };
                shape.ScalarSubquery |= query && !condition && frame.State != FromState.Expect && !(i > 0 && tokens[i - 1] is { Word: true, Text: "as" });
                shape.NamesColumns |= frame.State == FromState.List; // "from (…) as v(a, b)", whatever word the alias is
                frames.Push(new Frame(query, frame.Condition || query && condition));
                continue;
            }

            if (t.Is(")"))
            {
                frames.Pop();
                if (frames.Peek().State == FromState.Expect)
                {
                    frames.Peek().State = FromState.List; // a subquery in FROM; its alias may follow
                }

                continue;
            }

            if (!frame.Query)
            {
                continue;
            }

            if (frame.State == FromState.Expect)
            {
                if (!t.Word)
                {
                    return t.Text;
                }

                var qualified = i + 2 < tokens.Count && tokens[i + 1].Is(".") && tokens[i + 2].Word;
                var name = qualified ? tokens[i + 2].Text : t.Text;
                var next = i + (qualified ? 3 : 1);
                if (next < tokens.Count && tokens[next].Is("("))
                {
                    return name; // a function in FROM (generate_series, dblink…)
                }

                if (qualified ? t.Text == Schema && AllowedViews.Contains(name) : AllowedViews.Contains(name))
                {
                    views.Add($"{Schema}.{name}");
                }
                else if (qualified || !ctes.Contains(name))
                {
                    return qualified ? $"{t.Text}.{name}" : name;
                }

                shape.CountsVisits &= frame.Condition == (AllowedViews.Contains(name) && name != PatientView);
                frame.State = FromState.List;
                i = next - 1;
                continue;
            }

            if (t.Word && t.Text == "from" && !IsDistinctFrom(tokens, i))
            {
                frame.State = FromState.Expect;
            }
            else if (t.Word && t.Text == "join" || t.Is(",") && frame.State == FromState.List)
            {
                frame.State = FromState.Expect;
                shape.SeveralItems = true;
            }
            else if (t.Word && EndFrom.Contains(t.Text))
            {
                frame.State = FromState.None;
            }
        }

        return frames.Peek().State == FromState.Expect ? "end of query" : null;
    }

    // count(…) as patients, outside every parenthesis (the outer select list).
    private static bool CountsPatients(List<Token> tokens)
    {
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (depth == 0 && tokens[i].Text == "count" && i + 1 < tokens.Count && tokens[i + 1].Is("("))
            {
                var j = i + 1;
                var inner = 0;
                do
                {
                    inner += tokens[j].Is("(") ? 1 : tokens[j].Is(")") ? -1 : 0;
                    j++;
                }
                while (inner > 0 && j < tokens.Count);

                if (j == i + 4 && tokens[i + 2].Is("*") && j + 1 < tokens.Count && tokens[j].Text == "as" && tokens[j + 1].Text == "patients")
                {
                    return true;
                }
            }

            depth += tokens[i].Is("(") ? 1 : tokens[i].Is(")") ? -1 : 0;
        }

        return false;
    }

    // "is [not] distinct from" compares two values; any other "distinct from" starts a FROM list.
    private static bool IsDistinctFrom(List<Token> tokens, int from) =>
        from > 1 && tokens[from - 1].Text == "distinct"
        && (tokens[from - 2].Text == "is" || tokens[from - 2].Text == "not" && from > 2 && tokens[from - 3].Text == "is");

    private static bool OrdersRows(List<Token> tokens)
    {
        var depth = 0;
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            depth += tokens[i].Is("(") ? 1 : tokens[i].Is(")") ? -1 : 0;
            if (depth == 0 && tokens[i].Text == "order" && tokens[i + 1].Text == "by")
            {
                return true;
            }
        }

        return false;
    }

    private const string Symbols = "(),.*+-/%<>=!:";

    private static (List<Token>? Tokens, string? Error) Lex(string s)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            // Only these: PostgreSQL reads any byte of 0x80 or more as a letter, so to it a no-break space joins two words.
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                i++;
            }
            else if (c == '-' && At(s, i + 1) == '-' || c == '/' && At(s, i + 1) == '*')
            {
                return Fail("comment");
            }
            else if (c == ';')
            {
                return Fail("multiple_statements");
            }
            else if (c == '"')
            {
                return Fail("quoted_identifier");
            }
            else if (c == '\'')
            {
                if (i > 0 && (char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_'))
                {
                    return Fail("escape_string"); // e'…', b'…', x'…': read differently by the server
                }

                var j = i + 1;
                while (true)
                {
                    if (j >= s.Length)
                    {
                        return Fail("unterminated_string");
                    }

                    if (s[j] == '\'' && At(s, j + 1) == '\'')
                    {
                        j += 2;
                    }
                    else if (s[j] == '\'')
                    {
                        break;
                    }
                    else
                    {
                        j++;
                    }
                }

                tokens.Add(new Token(s[i..(j + 1)], false));
                i = j + 1;
            }
            else if (c == '&')
            {
                return Fail(At(s, i + 1) == '\'' ? "escape_string" : "forbidden_operator");
            }
            else if (c == '|')
            {
                return Fail("forbidden_operator");
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var j = i;
                while (j < s.Length && (char.IsAsciiLetterOrDigit(s[j]) || s[j] == '_'))
                {
                    j++;
                }

                tokens.Add(new Token(s[i..j].ToLowerInvariant(), true));
                i = j;
            }
            else if (char.IsAsciiDigit(c))
            {
                var j = i;
                while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] == '.'))
                {
                    j++;
                }

                tokens.Add(new Token(s[i..j], false));
                i = j;
            }
            else if (c == ':' && At(s, i + 1) == ':')
            {
                tokens.Add(new Token("::", false));
                i += 2;
            }
            else if (Symbols.Contains(c, StringComparison.Ordinal) && c != ':')
            {
                tokens.Add(new Token(c.ToString(), false));
                i++;
            }
            else
            {
                return Fail("forbidden_character");
            }
        }

        return (tokens, null);
    }

    private static (List<Token>? Tokens, string? Error) Fail(string code) => (null, code);

    private static char At(string s, int i) => i < s.Length ? s[i] : '\0';

    private enum FromState
    {
        None,
        Expect,
        List,
    }

    /// <summary>What the FROM walk saw; it matters only when the query reads visits.</summary>
    private sealed class Shape
    {
        public bool SeveralItems { get; set; }

        /// <summary>Visits (or a CTE) in every FROM, and only the other views after "in" or "exists".</summary>
        public bool CountsVisits { get; set; } = true;

        public bool ScalarSubquery { get; set; }

        public bool NamesColumns { get; set; }
    }

    private sealed class Frame(bool query, bool condition)
    {
        public bool Query { get; } = query;

        /// <summary>Inside a subquery after "in" or "exists": it picks rows, its own rows are not counted.</summary>
        public bool Condition { get; } = condition;

        public FromState State { get; set; }
    }

    private readonly record struct Token(string Text, bool Word)
    {
        public bool Is(string symbol) => !Word && Text == symbol;
    }
}
