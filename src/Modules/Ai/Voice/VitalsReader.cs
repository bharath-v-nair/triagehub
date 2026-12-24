namespace TriageHub.Modules.Ai.Voice;

/// <summary>Why a sign is left empty. The screen has a sentence for each.</summary>
internal static class VitalProblems
{
    public const string NotInTranscript = "not_in_transcript";
    public const string OtherNumber = "other_number";
    public const string OtherSign = "other_sign";
    public const string SaidTwice = "said_twice";
    public const string TakenBack = "taken_back";
    public const string NotSure = "not_sure";
    public const string Unreadable = "unreadable";
    public const string OutOfRange = "out_of_range";
    public const string WrongUnit = "wrong_unit";
    public const string TalksToProgram = "talks_to_program";
}

/// <param name="Values">One number, two for a blood pressure; empty for AVPU.</param>
/// <param name="Unit">What stands behind the number, if anything.</param>
internal sealed record Reading(string Sign, IReadOnlyList<decimal> Values, string? Unit, int Start, int End, string? Problem, string? Avpu = null);

/// <param name="Signs">The last reading of each sign that the words name clearly, or the reason why it is not clear.</param>
/// <param name="Free">Numbers that no word claims. Only for these can the model's own reading count.</param>
internal sealed record VitalsRead(IReadOnlyDictionary<string, Reading> Signs, IReadOnlyList<Spoken> Free, bool TalksToProgram);

/// <summary>
/// Reads a transcript in plain code (ADR 0048): which number stands beside which sign, in the order people speak, with
/// corrections. It answers only when the words leave one reading; everything else is a named problem, never a guess.
/// </summary>
internal static class VitalsReader
{
    private sealed record Item(char Kind, string Name, Spoken First, Spoken Last, int At, int After)
    {
        public const char Sign = 'S', Number = 'N', Cue = 'C', Avpu = 'A', Doubt = 'D', Unit = 'U', Stop = '.', Word = 'w';
    }

    public static VitalsRead Read(string transcript)
    {
        var items = Items(SpokenNumbers.Read(transcript));
        var talks = items.Any(i => i.Kind == Item.Word && VitalWords.ToAProgram.Contains(i.First.Text));
        var numbersFirst = NumbersFirst(items);
        var said = new Dictionary<string, List<Reading>>(StringComparer.Ordinal);
        var claimed = new HashSet<int>();
        string? last = null;

        for (var i = 0; i < items.Count; i++)
        {
            switch (items[i].Kind)
            {
                case Item.Sign:
                    var sign = items[i].Name;
                    var found = numbersFirst ? Before(items, i, claimed) : After(items, i, claimed);
                    if (found is null)
                    {
                        break;
                    }

                    if (sign != VitalWords.Other)
                    {
                        Add(said, sign, found with { Sign = sign, Problem = found.Problem ?? Fits(sign, found) });
                        last = sign;
                    }
                    else
                    {
                        last = null;
                    }

                    break;
                case Item.Avpu:
                    var not = Enumerable.Range(Math.Max(0, i - 2), Math.Min(i, 2)).Any(k => items[k].Kind is Item.Doubt or Item.Cue);
                    Add(said, "avpu", new Reading("avpu", [], null, items[i].First.Start, items[i].Last.End, not ? VitalProblems.NotSure : null, items[i].Name));
                    last = "avpu";
                    break;
                case Item.Cue when last is not null:
                    // "no, 98": the next number belongs to the last sign. "sorry" with another sign or nothing behind it takes the value back.
                    var next = items.FindIndex(i + 1, x => x.Kind is Item.Number or Item.Sign or Item.Avpu);
                    if (next >= 0 && items[next].Kind == Item.Number && next - i <= 4 && !numbersFirst && Take(items, next, last, claimed) is { } corrected)
                    {
                        said[last] = [corrected with { Sign = last, Problem = corrected.Problem ?? Fits(last, corrected) }];
                    }
                    else if (next >= 0 && items[next].Name == last)
                    {
                        said.Remove(last); // "pulse 98, sorry, pulse 89"
                    }
                    else if (VitalWords.TakeBack.Contains(items[i].First.Text))
                    {
                        said[last] = [said[last][^1] with { Problem = VitalProblems.TakenBack }];
                    }

                    break;
            }
        }

        var signs = said.ToDictionary(s => s.Key, s => s.Value.DistinctBy(r => (string.Join('/', r.Values), r.Avpu, r.Problem)).Count() == 1
            ? s.Value[^1]
            : s.Value[^1] with { Problem = VitalProblems.SaidTwice }, StringComparer.Ordinal);
        var free = items.Select((item, i) => (item, i)).Where(x => x.item.Kind == Item.Number && !claimed.Contains(x.i) && !Doubtful(items, x.i, x.i)
            && !(UnitBehind(items, x.i) is { } unit && VitalWords.Units[unit].Length == 0)).Select(x => x.item.First).ToList();
        return new VitalsRead(signs, free, talks);
    }

    private static void Add(Dictionary<string, List<Reading>> said, string sign, Reading reading)
    {
        if (!said.TryGetValue(sign, out var list))
        {
            said[sign] = list = [];
        }

        list.Add(reading);
    }

    /// <summary>The number behind a sign. A number right in front of it too means that both orders are possible: not clear.</summary>
    private static Reading? After(List<Item> items, int sign, HashSet<int> claimed)
    {
        var next = items.FindIndex(sign + 1, x => x.Kind is Item.Number or Item.Sign or Item.Avpu);
        var behind = next >= 0 && items[next].Kind == Item.Number && next - sign <= 8 ? next : -1;
        var front = InFront(items, sign, claimed);
        if (behind < 0)
        {
            return front < 0 ? null : Take(items, front, items[sign].Name, claimed);
        }

        var reading = Take(items, behind, items[sign].Name, claimed);
        return reading is null ? null
            : front >= 0 && items[sign].Name != VitalWords.Other ? reading with { Problem = VitalProblems.NotSure }
            : Doubtful(items, sign, behind) ? reading with { Problem = reading.Problem ?? VitalProblems.NotSure }
            : reading;
    }

    private static Reading? Before(List<Item> items, int sign, HashSet<int> claimed)
    {
        var front = InFront(items, sign, claimed);
        return front < 0 ? null : Take(items, front, items[sign].Name, claimed);
    }

    /// <summary>A number that nobody has claimed, at most two words in front of the sign, in the same sentence. For a pair, its first number.</summary>
    private static int InFront(List<Item> items, int sign, HashSet<int> claimed)
    {
        for (int i = sign - 1, words = 0; i >= 0 && words <= 2; i--)
        {
            switch (items[i].Kind)
            {
                case Item.Number:
                    if (claimed.Contains(i) || (UnitBehind(items, i) is { } unit && VitalWords.Units[unit].Length == 0))
                    {
                        return -1;
                    }

                    var first = Enumerable.Range(1, 3).Select(back => i - back).FirstOrDefault(k => k >= 0 && items[k].Kind == Item.Number && !claimed.Contains(k) && Pair(items, k) == i, -1);
                    return first >= 0 ? first : i;
                case Item.Word or Item.Unit:
                    words++;
                    break;
                default:
                    return -1;
            }
        }

        return -1;
    }

    /// <summary>Claims the number (or the pair) and says what is wrong with it; null when it is no vital sign ("4 litres").</summary>
    private static Reading? Take(List<Item> items, int at, string sign, HashSet<int> claimed)
    {
        claimed.Add(at);
        var (first, last) = (items[at].First, items[at].First);
        List<decimal> values = [first.Value!.Value];
        var end = at;
        if (Pair(items, at) is { } second and > 0)
        {
            claimed.Add(second);
            last = items[second].First;
            values.Add(last.Value!.Value);
            end = second;
        }

        var unit = UnitBehind(items, end);
        // "7 out of 10" and "7/10" are one pain score.
        if (sign == "painScore" && values.Count == 1 && end + 3 < items.Count && items[end + 1].First.Text == "out" && items[end + 3].Kind == Item.Number)
        {
            claimed.Add(end + 3);
            values.Add(items[end + 3].First.Value!.Value);
            end += 3;
        }

        if (unit is not null && VitalWords.Units[unit].Length == 0)
        {
            return sign is VitalWords.Other or "painScore" ? null : new Reading(sign, values, unit, first.Start, last.End, VitalProblems.WrongUnit);
        }

        // Another number right behind it, without a stop: "1 20" can be 120. A doubt behind it: "98 or 88", "120 yesterday".
        var after = end + 1 < items.Count ? items[end + 1] : null;
        var problem = after?.Kind == Item.Number ? VitalProblems.Unreadable
            : after?.First.Text is "-" or ":" or "/" && end + 2 < items.Count && items[end + 2].Kind == Item.Number ? VitalProblems.Unreadable
            : Doubtful(items, end, Math.Min(items.Count - 1, end + 3)) ? VitalProblems.NotSure
            : null;
        return new Reading(sign, values, unit, first.Start, last.End, problem);
    }

    /// <summary>The index of the second number of "120/80", "120 over 80", "120 80"; 0 when there is none.</summary>
    private static int Pair(List<Item> items, int at)
    {
        bool Number(int i) => i < items.Count && items[i].Kind == Item.Number;
        if (items[at].First.Value < 30 && !(items.ElementAtOrDefault(at + 1)?.First.Text is "/" or "by"))
        {
            return 0;
        }

        return Number(at + 1) ? at + 1 : Number(at + 2) && items[at + 1].First.Text is "/" or "over" or "by" or "-" or "ബൈ" or "ഓവർ" ? at + 2 : 0;
    }

    private static string? Fits(string sign, Reading reading)
    {
        if (reading.Unit is { } unit && !VitalWords.Units[unit].Contains(sign))
        {
            return VitalProblems.WrongUnit;
        }

        return sign switch
        {
            VitalWords.BloodPressure => reading.Values.Count == 2 ? null : VitalProblems.Unreadable,
            "painScore" => reading.Values.Count == 2 && reading.Values[1] != 10 ? VitalProblems.Unreadable : null,
            _ => reading.Values.Count == 1 ? null : VitalProblems.Unreadable,
        };
    }

    private static bool Doubtful(List<Item> items, int from, int to)
    {
        for (var i = from; i <= to; i++)
        {
            if (i > from && items[i].Kind is Item.Stop or Item.Sign && i != to)
            {
                return items.Take(i).Skip(from).Any(x => x.Kind == Item.Doubt);
            }

            if (items[i].Kind == Item.Doubt)
            {
                return true;
            }
        }

        return false;
    }

    private static string? UnitBehind(List<Item> items, int number)
    {
        string? unit = null;
        for (var i = number + 1; i < items.Count && items[i].Kind == Item.Unit; i++) // "38 degrees celsius": the last word decides
        {
            unit = items[i].First.Text;
        }

        return unit;
    }

    /// <summary>"88 pulse, 97 saturation": every sign stands behind its number, from the first word to the last.</summary>
    private static bool NumbersFirst(List<Item> items)
    {
        var order = string.Concat(items.Where(i => i.Kind is Item.Sign or Item.Number).Select(i => i.Kind)).Replace("NN", "N", StringComparison.Ordinal);
        return order.StartsWith("NS", StringComparison.Ordinal) && order.Replace("NS", "", StringComparison.Ordinal).Length == 0;
    }

    private static List<Item> Items(List<Spoken> spoken)
    {
        var items = new List<Item>();
        for (var i = 0; i < spoken.Count;)
        {
            bool Here(string[] words) => i + words.Length <= spoken.Count && !words.Where((w, k) => !Word(spoken[i + k], w)).Any();
            void Next(char kind, string name, int length)
            {
                items.Add(new Item(kind, name, spoken[i], spoken[i + length - 1], i, i + length));
                i += length;
            }

            var here = spoken[i];
            if (VitalWords.Avpu.FirstOrDefault(a => Here(a.Words)) is { Words: { } state } avpu)
            {
                Next(Item.Avpu, avpu.Value, state.Length);
            }
            else if (VitalWords.Signs.FirstOrDefault(s => Here(s.Words)) is { Words: { } words } sign)
            {
                Next(Item.Sign, sign.Sign, words.Length);
            }
            else if (here.Value is not null)
            {
                Next(Item.Number, "", 1);
            }
            else if (VitalWords.Cues.FirstOrDefault(Here) is { } cue)
            {
                Next(Item.Cue, "", cue.Length);
            }
            else if (items.Count > 0 && items[^1].Kind is Item.Number or Item.Unit && VitalWords.Units.ContainsKey(here.Text))
            {
                Next(Item.Unit, here.Text, 1);
            }
            else
            {
                Next(VitalWords.Doubt.Contains(here.Text) ? Item.Doubt : here.Text is "." or "," or ";" or "?" or "!" or "and" or "പിന്നെ" ? Item.Stop : Item.Word, "", 1);
            }
        }

        return items;
    }

    /// <summary>The word itself; "2" in "sp o 2" is a number for the reader, so it is compared as one.</summary>
    private static bool Word(Spoken spoken, string word) => spoken.Text == word || (spoken.Value == 2 && word == "2");
}
