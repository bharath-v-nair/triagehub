namespace TriageHub.Modules.Ai.Voice;

/// <summary>Why a sign is left empty. The screen has a sentence for each.</summary>
internal static class VitalProblems
{
    public const string NotProposed = "not_proposed";
    public const string NotInTranscript = "not_in_transcript";
    public const string OtherNumber = "other_number";
    public const string OtherSign = "other_sign";
    public const string SignNotNamed = "sign_not_named";
    public const string OtherPerson = "other_person";
    public const string SaidTwice = "said_twice";
    public const string TakenBack = "taken_back";
    public const string NotSure = "not_sure";
    public const string Unreadable = "unreadable";
    public const string OutOfRange = "out_of_range";
    public const string WrongUnit = "wrong_unit";
    public const string TalksToProgram = "talks_to_program";
}

/// <param name="Numbers">One number, two for a blood pressure; empty for AVPU.</param>
/// <param name="Unit">What stands behind the number, if anything.</param>
/// <param name="Shown">The words for the nurse: from the sign to the number, with a correction in between.</param>
internal sealed record Reading(string Sign, IReadOnlyList<Spoken> Numbers, string? Unit, int Start, int End, Range Shown, string? Problem, string? Avpu = null)
{
    public IReadOnlyList<decimal> Values { get; } = [.. Numbers.Select(n => n.Value!.Value)];
}

/// <param name="Signs">The reading of each sign that the words name, or the reason why it is not clear.</param>
/// <param name="Problem">Set when nothing of the text may be used.</param>
internal sealed record VitalsRead(IReadOnlyDictionary<string, Reading> Signs, string? Problem);

/// <summary>
/// Reads a transcript in plain code (ADR 0048). The text is cut into blocks: a sign and everything up to the next sign. A
/// block gives a value only when it holds one number, or one clean correction, and every word in the same clause is a word
/// that the code knows as harmless. Everything else is a named problem, never a guess.
/// </summary>
internal static class VitalsReader
{
    private enum Kind
    {
        Word,
        Filler,
        Sign,
        Other,
        Avpu,
        Number,
        Unit,
        Cue,
        Now,
        Doubt,
        Stop,
    }

    private sealed record Item(Kind Kind, string Name, Spoken First, Spoken Last);

    /// <summary>One number or a pair, with its units: the items <c>From</c> to <c>To</c> - 1.</summary>
    private sealed record Group(int From, int To, List<Spoken> Numbers, string? Unit);

    public static VitalsRead Read(string transcript)
    {
        var spoken = SpokenNumbers.Read(transcript);
        var problem = spoken.Exists(s => VitalWords.ToAProgram.Contains(s.Text)) ? VitalProblems.TalksToProgram
            : spoken.Exists(s => VitalWords.OtherPerson.Contains(s.Text)) ? VitalProblems.OtherPerson : null;
        var items = Items(spoken);
        var heads = Enumerable.Range(0, items.Count).Where(i => items[i].Kind is Kind.Sign or Kind.Avpu).ToList();
        if (NumbersFirst(items, heads) is { } pairs)
        {
            return new VitalsRead(ByName(pairs), problem);
        }

        var readings = new List<Reading>();
        var clean = 0; // everything before this item belongs to a reading that is sure
        for (var h = 0; h < heads.Count; h++)
        {
            var (at, end) = (heads[h], h + 1 < heads.Count ? heads[h + 1] : items.Count);
            var before = Before(items, at, clean) && !Past(items, at) ? null : VitalProblems.NotSure;
            if (items[at].Kind == Kind.Avpu)
            {
                var sure = before is null && ClauseIsHarmless(items, at + 1, end) && !items.Skip(at + 1).Take(end - at - 1).Any(i => i.Kind is Kind.Doubt or Kind.Cue or Kind.Now);
                readings.Add(new Reading("avpu", [], null, items[at].First.Start, items[at].Last.End, items[at].First.Start..items[at].Last.End, sure ? null : VitalProblems.NotSure, items[at].Name));
                clean = at + 1;
                continue;
            }

            var (reading, readTo, dropped) = Block(items, at, end, h + 1 < heads.Count ? items[heads[h + 1]].Name : null);
            if (dropped)
            {
                clean = end;
            }
            else if (reading is not null)
            {
                reading = reading with { Problem = before ?? reading.Problem };
                readings.Add(reading);
                clean = reading.Problem is null ? readTo : at + 1;
            }
            else
            {
                // "sugar, 98 pulse, 97 saturation": a sign without a number, right behind the number of the sign before. Which of the
                // two owns it? The same question then stands for every number before it.
                if (clean > 0 && clean <= at && items.Skip(clean).Take(at - clean).All(i => i.Kind == Kind.Filler) && readings.Count > 0 && readings[^1].Values.Count > 0)
                {
                    readings = [.. readings.Select(r => r with { Problem = r.Problem ?? VitalProblems.NotSure })];
                }

                // "metformin for BP and sugar 500": the doubt in front of this sign goes on to the next one.
                clean = before is null || items.Skip(at).Take(end - at).Any(EndsClause) ? at + 1 : clean;
            }
        }

        return new VitalsRead(ByName(readings), problem);
    }

    private static Dictionary<string, Reading> ByName(IEnumerable<Reading> readings) => readings.GroupBy(r => r.Sign).ToDictionary(
        g => g.Key, g => g.DistinctBy(r => (string.Join('/', r.Values), r.Avpu, r.Problem)).Count() == 1 ? g.Last() : g.Last() with { Problem = VitalProblems.SaidTwice }, StringComparer.Ordinal);

    /// <summary>Reads the words behind one sign, up to the next sign.</summary>
    /// <returns>The reading, the item behind it, and whether the nurse takes it back to say the same sign again.</returns>
    private static (Reading? Reading, int ReadTo, bool Dropped) Block(List<Item> items, int at, int end, string? nextSign)
    {
        var sign = items[at].Name;
        var groups = Groups(items, at + 1, end, sign);
        if (groups.Count == 0)
        {
            return (null, at + 1, false);
        }

        var value = groups[^1];
        var cue = Enumerable.Range(at + 1, end - at - 1).LastOrDefault(i => items[i].Kind is Kind.Cue || (items[i].Kind == Kind.Now && i < value.From), -1);
        Reading Is(string? problem) => new(sign, value.Numbers, value.Unit, value.Numbers[0].Start, value.Numbers[^1].End, items[at].First.Start..value.Numbers[^1].End, problem);

        if (cue > value.From)
        {
            // "pulse 98, sorry, pulse 89": said again. "pulse 98, scratch that": taken back.
            return nextSign == sign && items.Skip(cue + 1).Take(end - cue - 1).All(i => i.Kind is Kind.Stop or Kind.Filler)
                ? (null, end, true)
                : (Is(VitalProblems.TakenBack), end, false);
        }

        // From the sign, or from the last "no", to the number: nothing but harmless words, and one comma at most.
        var from = Math.Max(at, cue) + 1;
        var between = items.Skip(from).Take(value.From - from).ToList();
        var after = items.Skip(value.To).Take(end - value.To);
        var clear = cue < 0 ? groups.Count == 1 : OnlyCorrected(items, at + 1, cue, groups);
        var sure = clear && !IsIllness(items, at, between) && !between.Exists(i => i is { Kind: Kind.Filler, First.Text: "on", Last.Text: "oxygen" or "o2" }) && between.All(i => i.Kind is Kind.Filler or Kind.Stop) && between.Count(i => i.Kind == Kind.Stop) <= 1
            && ClauseIsHarmless(items, value.To, end) && !after.Any(i => i.Kind == Kind.Doubt || VitalWords.Medicine.Contains(i.First.Text));
        return (Is(sure ? Fits(sign, value) : cue > 0 ? VitalProblems.TakenBack : value.Numbers.Count > 1 && sign != VitalWords.BloodPressure ? VitalProblems.Unreadable : VitalProblems.NotSure), value.To, false);
    }

    /// <summary>
    /// What a correction replaces must be this sign's own number: "pulse 98, gave Pan 40, sorry, 80" corrects the dose. And "no"
    /// without a number before it is no correction ("pain no 5"). "Now" replaces only a value of the past, and stands before the
    /// new one: in "SpO2 88 now, 95 on oxygen" it belongs to the 88.
    /// </summary>
    private static bool OnlyCorrected(List<Item> items, int from, int cue, List<Group> groups) =>
        (items[cue].Kind == Kind.Now ? NowReplaces(items, from, cue, groups) : groups.Exists(g => g.To <= cue))
        && Enumerable.Range(from, cue - from).Where(i => !groups.Exists(g => g.From <= i && i < g.To))
            .All(i => items[i].Kind is not (Kind.Word or Kind.Other or Kind.Unit));

    private static bool NowReplaces(List<Item> items, int from, int now, List<Group> groups) =>
        !groups.Exists(g => g.To <= now)
        || (items[now + 1].Kind != Kind.Stop && items.Skip(from).Take(now - from).Any(i => VitalWords.Past.Contains(i.First.Text)));

    /// <summary>"Sugar und, 56, male", "has sugar, 56, male": an illness that the patient has, and then the age.</summary>
    private static bool IsIllness(List<Item> items, int sign, List<Item> between) =>
        between.Exists(i => i.First.Text is "und" or "undu" or "ഉണ്ട്")
        || (sign > 0 && items[sign - 1].First.Text == "has" && between.Exists(i => i.Kind == Kind.Stop));

    /// <summary>"Yesterday pulse was 120 and BP 180/110": a word of the past covers every sign behind it, until the nurse says "now".</summary>
    private static bool Past(List<Item> items, int at) =>
        items.FindLastIndex(at, at + 1, i => VitalWords.Past.Contains(i.First.Text)) > items.FindLastIndex(at, at + 1, i => i.Kind == Kind.Now);

    /// <summary>The words in front of a sign: harmless in the same clause, without doubt further back.</summary>
    private static bool Before(List<Item> items, int sign, int clean)
    {
        var clause = true;
        for (var i = sign - 1; i >= clean; i--)
        {
            if (items[i].Kind == Kind.Now)
            {
                return true;
            }

            clause &= !EndsClause(items[i]);
            // "no pulse 98" is not a correction; "sorry pulse 89" is one.
            if (items[i].Kind == Kind.Doubt || (items[i] is { Kind: Kind.Cue, First.Text: "no" } && i == sign - 1)
                || (clause && items[i].Kind is Kind.Word or Kind.Number or Kind.Unit or Kind.Other && !Harmless(items, i)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>"And" joins: "sugar 500 and metformin given" is one clause.</summary>
    private static bool EndsClause(Item item) => item is { Kind: Kind.Stop, First.Text: not ("and" or "പിന്നെ") };

    private static bool ClauseIsHarmless(List<Item> items, int from, int end)
    {
        for (var i = from; i < end && !EndsClause(items[i]); i++)
        {
            if (items[i].Kind is not (Kind.Filler or Kind.Cue or Kind.Now or Kind.Stop) && !Harmless(items, i))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>"weight 60 kg", "oxygen 4 litres", "for 3 days": a number of something else, with the word that names it.</summary>
    private static bool Harmless(List<Item> items, int i)
    {
        int Skip(int k, int step)
        {
            for (k += step; k >= 0 && k < items.Count && items[k].Kind == Kind.Filler; k += step)
            {
            }

            return k;
        }

        bool Is(int k, Kind kind) => k >= 0 && k < items.Count && items[k].Kind == kind;
        bool Foreign(int k) => Is(k, Kind.Unit) && VitalWords.Units[items[k].Name].Length == 0;
        return items[i].Kind switch
        {
            Kind.Number => Foreign(i + 1) || (Is(Skip(i, -1), Kind.Other) && !Is(i + 1, Kind.Unit)),
            Kind.Unit => Foreign(i),
            Kind.Other => Is(Skip(i, 1), Kind.Number) && Harmless(items, Skip(i, 1)),
            _ => false,
        };
    }

    private static List<Group> Groups(List<Item> items, int from, int end, string sign)
    {
        var groups = new List<Group>();
        for (var i = from; i < end;)
        {
            if (items[i].Kind != Kind.Number)
            {
                i++;
                continue;
            }

            var group = GroupAt(items, i, end, sign);
            // A foreign unit right behind the only number of a sign ("sugar 7 mmol") is a wrong unit; elsewhere it is a number of something else.
            if (!Harmless(items, i) || (group.Unit == "mmol" && groups.Count == 0))
            {
                groups.Add(group);
            }

            i = group.To;
        }

        return groups;
    }

    private static Group GroupAt(List<Item> items, int at, int end, string sign)
    {
        bool Number(int i) => i < end && items[i].Kind == Kind.Number;
        string Text(int i) => i < end ? items[i].First.Text : "";
        List<Spoken> numbers = [items[at].First];
        var to = at + 1;
        if (Number(to))
        {
            numbers.Add(items[to++].First);
        }
        else if (Text(to) is "/" or "over" or "by" or "-" or "ബൈ" or "ഓവർ" && Number(to + 1))
        {
            numbers.Add(items[to + 1].First);
            to += 2;
        }
        else if (sign == "painScore" && Text(to) == "out" && Text(to + 1) == "of" && Number(to + 2))
        {
            numbers.Add(items[to + 2].First);
            to += 3;
        }

        string? unit = null;
        for (; to < end && items[to].Kind == Kind.Unit; to++) // "38 degrees celsius": the last word decides
        {
            unit = items[to].Name;
        }

        return new Group(at, to, numbers, unit);
    }

    private static string? Fits(string sign, Group group)
    {
        if (group.Unit is { } unit && !VitalWords.Units[unit].Contains(sign))
        {
            return VitalProblems.WrongUnit;
        }

        return sign switch
        {
            VitalWords.BloodPressure => group.Numbers.Count == 2 ? null : VitalProblems.Unreadable,
            "painScore" => group.Numbers.Count == 2 && group.Numbers[1].Value != 10 ? VitalProblems.Unreadable : null,
            _ => group.Numbers.Count == 1 ? null : VitalProblems.Unreadable,
        };
    }

    /// <summary>"88 pulse, 97 saturation": the whole text is numbers, each with its sign right behind it, and nothing else.</summary>
    private static List<Reading>? NumbersFirst(List<Item> items, List<int> heads)
    {
        var readings = new List<Reading>();
        var i = 0;
        foreach (var at in heads)
        {
            while (i < at && items[i].Kind is Kind.Stop or Kind.Filler)
            {
                i++;
            }

            if (items[at].Kind != Kind.Sign || i >= at || items[i].Kind != Kind.Number || GroupAt(items, i, at, items[at].Name) is not { } group
                || items.Skip(group.To).Take(at - group.To).Any(x => x.Kind != Kind.Filler))
            {
                return null;
            }

            readings.Add(new Reading(items[at].Name, group.Numbers, group.Unit, group.Numbers[0].Start, group.Numbers[^1].End, group.Numbers[0].Start..items[at].Last.End, Fits(items[at].Name, group)));
            i = at + 1;
        }

        return readings.Count > 0 && items.Skip(i).All(x => x.Kind is Kind.Stop or Kind.Filler) ? readings : null;
    }

    private static List<Item> Items(List<Spoken> spoken)
    {
        var items = new List<Item>();
        for (var i = 0; i < spoken.Count;)
        {
            // "2" in "sp o 2" is a number for the reader, so it is compared as one.
            bool Here(string[] words) => i + words.Length <= spoken.Count && !words.Where((w, k) => spoken[i + k].Text != w && !(w == "2" && spoken[i + k].Value == 2)).Any();
            void Next(Kind kind, string name, int length)
            {
                items.Add(new Item(kind, name, spoken[i], spoken[i + length - 1]));
                i += length;
            }

            var here = spoken[i];
            if (VitalWords.Fillers.FirstOrDefault(f => f.Length > 1 && Here(f)) is { } phrase)
            {
                Next(Kind.Filler, "", phrase.Length);
            }
            else if (VitalWords.Avpu.FirstOrDefault(a => Here(a.Words)) is { Words: { } state } avpu)
            {
                Next(Kind.Avpu, avpu.Value, state.Length);
            }
            else if (VitalWords.Signs.FirstOrDefault(s => Here(s.Words)) is { Words: { } words } sign)
            {
                Next(sign.Sign == VitalWords.Other ? Kind.Other : Kind.Sign, sign.Sign, words.Length);
            }
            else if (here.Value is not null)
            {
                Next(Kind.Number, "", 1);
            }
            else if (VitalWords.Cues.FirstOrDefault(Here) is { } cue)
            {
                Next(Kind.Cue, "", cue.Length);
            }
            else if (items.Count > 0 && items[^1].Kind is Kind.Number or Kind.Unit && VitalWords.Units.ContainsKey(here.Text))
            {
                Next(Kind.Unit, here.Text, 1);
            }
            else
            {
                Next(VitalWords.Nows.Any(Here) ? Kind.Now : VitalWords.Doubt.Contains(here.Text) ? Kind.Doubt : VitalWords.Fillers.Any(f => f.Length == 1 && Here(f)) ? Kind.Filler
                    : here.Text is "." or "," or ";" or "!" or "and" or "പിന്നെ" ? Kind.Stop : Kind.Word, "", 1);
            }
        }

        return items;
    }
}
