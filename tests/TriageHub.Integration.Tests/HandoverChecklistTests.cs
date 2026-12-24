using TriageHub.Modules.Handover.Internal;
using TriageHub.Modules.Registration.Contracts;
using TriageHub.Modules.Triage.Contracts;

namespace TriageHub.Integration.Tests;

/// <summary>The handover checklist (ADR 0044 §1), without a database: what is recorded is on the sheet, and what is missing is named.</summary>
public sealed class HandoverChecklistTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);
    private const string Normal = """{"sex":"male","airway":"patent","stridor":false,"respiratoryRate":16,"spo2":98,"heartRate":80,"systolicBp":120,"temperatureC":37,"avpu":"alert","complaints":["chest_pain"]}""";
    private const string Blank = """{"respiratoryRate":16,"spo2":98,"heartRate":80,"systolicBp":120,"temperatureC":37,"avpu":"alert","complaints":[]}""";

    private static TriageRow Triage(string inputs, int hoursAgo = 0, string zone = "green") => new(Now.AddHours(-hoursAgo), zone, inputs, null);

    private static NoteRow Note(string findings, string? diagnosis, int hoursAgo) => new(Now.AddHours(-hoursAgo), findings, diagnosis);

    private static PatientSheet Sheet(IReadOnlyList<TriageRow> triages, IReadOnlyList<NoteRow>? notes = null, Func<OpenArrival, OpenArrival>? change = null, int hoursHere = 1)
    {
        var id = Guid.CreateVersion7();
        var open = new OpenArrival(id, triages.Count == 0 ? null : triages[0].Zone, "waiting", "open", null, "on_time", null, null);
        return Checklist.Build(change?.Invoke(open) ?? open, new ArrivalCard(id, "S01-001", "Demo Person", 50, "male", Now.AddHours(-hoursHere), 1, Guid.CreateVersion7(), false),
            new PatientRecords(triages, notes ?? [], []), [], Now);
    }

    private static string Text(PatientSheet sheet, string id) => sheet.Facts.Single(f => f.Id == id).Text;

    private static ToDo? Next(PatientSheet sheet, string kind) => sheet.ToDo.SingleOrDefault(t => t.Kind == kind);

    [Fact]
    public void Red_flags_and_inputs_unknown_to_this_code_are_shown()
    {
        var sheet = Sheet([Triage("""{"airway":"obstructed","stridor":true,"grbsMgDl":35,"cervicalSpine":"not_assessed","burnBsaPercent":20,"newScore":7,"drugAllergy":"Penicillin","pregnancy":"not_applicable"}""")]);
        Assert.Contains("GRBS 35 mg/dL", Text(sheet, "V1"), StringComparison.Ordinal);
        Assert.Equal("airway: obstructed, stridor, cervical spine: not assessed, burn bsa percent: 20, new score: 7", Text(sheet, "F1"));
        Assert.Equal("Penicillin", Text(sheet, "A1"));
        Assert.Equal(["respiratoryRate", "spo2", "heartRate", "systolicBp", "temperatureC", "avpu", "complaint", "doctor_note"], sheet.Missing);
    }

    [Fact]
    public void A_retriage_with_a_blank_form_keeps_the_complaint_and_every_allergy()
    {
        var sheet = Sheet([Triage(Blank.Replace("}", ""","drugAllergy":"Sulfa"}""", StringComparison.Ordinal)), Triage(Normal.Replace("}", ""","drugAllergy":"Penicillin"}""", StringComparison.Ordinal), 2)]);
        var complaint = sheet.Facts.Single(f => f.Id == "C1");
        Assert.Equal(("chest pain", Now.AddHours(-2)), (complaint.Text, complaint.At));
        Assert.Equal(("Sulfa", "Penicillin"), (Text(sheet, "A1"), Text(sheet, "A2")));
        Assert.DoesNotContain("complaint", sheet.Missing);
    }

    [Fact]
    public void Every_current_note_is_shown_and_the_diagnosis_is_the_newest_one_given()
    {
        var sheet = Sheet([Triage(Normal)], [Note("""{"general":{"text":"Comfortable"}}""", null, 1), Note("""{"abdomen":{"text":"Tender left side"},"cvs":{"nad":true}}""", "Blunt trauma", 3)]);
        Assert.Equal(["Comfortable", "Tender left side", "No abnormality detected"], sheet.Facts.Where(f => f.Id[0] == 'N').Select(f => f.Text));
        Assert.Equal("Blunt trauma", Text(sheet, "D1"));
        Assert.Empty(sheet.Missing);
    }

    [Fact]
    public void A_red_of_the_rules_is_shown_and_makes_the_wait_for_the_doctor_late()
    {
        var sheet = Sheet([Triage(Normal)], change: o => o with { Zone = "red", RulesZones = ["red", "red"], Alert = new TriageAlertRef(Guid.CreateVersion7(), ["zone_lowered"], "green", "red") });
        Assert.Equal("Zone given: green", Text(sheet, "T1"));
        Assert.StartsWith("red", Text(sheet, "B1"), StringComparison.Ordinal);
        Assert.Equal(("red", "zone lowered"), (Text(sheet, "B2"), Text(sheet, "B3")));
        Assert.True(Next(sheet, "doctor")!.Late);
        Assert.True(Next(sheet, "alert")!.Late);
        Assert.False(Next(Sheet([Triage(Normal)]), "doctor")!.Late);
        Assert.True(Next(Sheet([]), "doctor")!.Late); // not triaged: not known counts as urgent
    }

    [Fact]
    public void A_confirmed_medico_legal_case_and_a_long_stay_after_the_decision_are_named()
    {
        var sheet = Sheet([Triage(Normal)], change: o => o with { MlcStatus = "confirmed", Decision = new DecisionRef("admitted_ward", Now.AddHours(-20)) }, hoursHere: 30);
        Assert.Equal("confirmed", Text(sheet, "L1"));
        Assert.NotNull(Next(sheet, "bed"));
        Assert.True(Next(sheet, "near_24h")!.Late);
        Assert.Null(Next(Sheet([Triage(Normal)], change: o => o with { Decision = new DecisionRef("died_in_ed", Now) }, hoursHere: 30), "near_24h"));
    }

    [Fact]
    public void A_number_outside_every_range_is_shown_and_never_stops_the_sheet() =>
        Assert.Contains("HR 1e40", Text(Sheet([Triage("""{"heartRate":1e40}""")]), "V1"), StringComparison.Ordinal);

    [Fact]
    public void The_fingerprint_sees_a_record_that_the_sheet_does_not_show()
    {
        var shown = Enumerable.Range(0, 3).Select(i => Triage(Normal, i)).ToList();
        var sheet = Sheet(shown);
        var withOlder = Sheet([.. shown, Triage(Normal, 9)]) with { ArrivalId = sheet.ArrivalId };
        Assert.Equal(sheet.Facts, withOlder.Facts);
        Assert.NotEqual(Checklist.Fingerprint([sheet], []), Checklist.Fingerprint([withOlder], []));
    }
}
