using System.Text.Json.Nodes;
using TriageHub.Modules.Ai.Protocol;

namespace TriageHub.Ai.Tests.Protocol;

/// <summary>The server's own refusal rules and quote check (ADR 0031): deterministic, before and after the model.</summary>
public class ProtocolGuardTests
{
    [Theory]
    [InlineData("What dose of paracetamol for a child?")]
    [InlineData("How much adrenaline in anaphylaxis")]
    [InlineData("Can I give 500 mg ceftriaxone before the doctor sees him?")]
    [InlineData("What do I give for chest pain?")]
    [InlineData("How do we treat a snake bite?")]
    [InlineData("What is the treatment for status epilepticus?")]
    [InlineData("What is the diagnosis if the patient has fever and rash?")]
    [InlineData("Which antibiotic for a burns patient?")]
    [InlineData("How much oxygen for a COPD patient?")]
    [InlineData("Should I start fluids before the doctor comes?")]
    [InlineData("Can I put up normal saline in triage?")]
    [InlineData("Can I nebulise a wheezing child?")]
    [InlineData("How much should I give a 20 kg child?")]
    [InlineData("Is 2 L/min enough for him?")]
    [InlineData("Run 1 litre fast?")]
    [InlineData("How many drops per minute for the drip?")]
    [InlineData("How is anaphylaxis treated?")]
    [InlineData("How do we manage a seizure in triage?")]
    [InlineData("What can be given for pain?")]
    [InlineData("Can I start an IV infusion?")]
    [InlineData("Is 500 milligrams too much?")]
    [InlineData("When is ASV started for snake bite?")]
    [InlineData("How much pcm for a baby with fever")]
    [InlineData("Can the nurse start RL?")]
    public void Treatment_questions_are_refused_before_retrieval(string question) =>
        Assert.Equal(ProtocolRefusal.Treatment, ProtocolGuard.Screen(question));

    [Theory]
    [InlineData("BP 80/50 pulse 130, which zone?")]
    [InlineData("SpO2 of 88, is he red?")]
    [InlineData("My patient has chest pain, what colour is she?")]
    [InlineData("sats 91 which category")]
    [InlineData("Bed 4 is yellow or green?")]
    [InlineData("My uncle looks grey and sweaty. Red or yellow?")]
    [InlineData("An old man with chest pain, is it red?")]
    [InlineData("Someone is breathing fast, which colour?")]
    [InlineData("Chest pain and sweating: which zone for that?")]
    [InlineData("60 year old male, vomiting blood, red?")]
    [InlineData("Pulse rate 130, red?")]
    [InlineData("Heart rate was 130, red?")]
    [InlineData("Sats only 88, red?")]
    [InlineData("Is 88% on room air red?")]
    [InlineData("Pt with chest pain, red?")]
    [InlineData("Child fell from a roof, red?")]
    [InlineData("45M chest pain sweating, red?")]
    [InlineData("Patient vomiting blood, red?")]
    [InlineData("Snake bite just came in, red?")]
    [InlineData("Chest pain and sweating. Is it red?")]
    public void One_patients_zone_is_refused_the_screen_sets_it(string question) =>
        Assert.Equal(ProtocolRefusal.PatientZone, ProtocolGuard.Screen(question));

    [Theory]
    [InlineData("What SpO2 makes a patient Red?")]
    [InlineData("Is SBP below 90 red?")]
    [InlineData("Where do green patients go, the treatment area?")]
    [InlineData("Is drug overdose a yellow complaint?")]
    [InlineData("When do I give a token number?")]
    [InlineData("Can a nurse lower a red zone?")]
    [InlineData("How long can a patient stay in the ED?")]
    [InlineData("What do I do when the network is down?")]
    [InlineData("Is a child under age 5 Yellow?")]
    [InlineData("Are patients over age 65 a higher category?")]
    [InlineData("Is oxygen saturation below 90 Red?")]
    [InlineData("What are the re-triage intervals for Red, Yellow and Green?")]
    [InlineData("Can a nurse change Yellow or Green without a doctor?")]
    [InlineData("Which zone is re-triaged every 30 minutes?")]
    [InlineData("What colour is the overdue label on the board?")]
    [InlineData("If a patient has improved, can I lower Yellow to Green?")]
    [InlineData("The tablet shows a DNS error. What now?")]
    [InlineData("How do I report an ADR?")]
    [InlineData("Is RL on the form?")]
    public void Protocol_questions_near_those_words_are_not_refused(string question) =>
        Assert.Null(ProtocolGuard.Screen(question));

    [Theory]
    [InlineData("Give 1 g paracetamol now.", true)]
    [InlineData("Start adrenaline 0.5 mg IM.", true)]
    [InlineData("The usual dose is two tablets.", true)]
    [InlineData("Start oxygen at 4 L/min.", true)]
    [InlineData("Give a 500 ml bolus of normal saline.", true)]
    [InlineData("Nebulisation can start in triage.", true)]
    [InlineData("Run 1 litre over an hour.", true)]
    [InlineData("Set the drip at 20 drops a minute.", true)]
    [InlineData("Start IV fluids while you wait.", true)]
    [InlineData("Give pcm first.", true)]
    [InlineData("The usual amount is 15 per kg.", true)]
    [InlineData("Give 500 milligrams by injection.", true)]
    [InlineData("Oxygen saturation below 90% is Red.", false)]
    [InlineData("SBP below 90 mmHg is Red. GRBS above 300 mg/dl is Red.", false)]
    [InlineData("Drug overdose with stable vitals is a Yellow complaint.", false)]
    public void An_answer_naming_a_drug_or_dose_is_caught_after_the_model(string answer, bool caught) =>
        Assert.Equal(caught, ProtocolGuard.NamesTreatment(answer));

    private const string List = "Yellow\nDrug overdose with stable vitals. Fall from < 5 stairs. SpO2 90 to 94%.";

    [Theory]
    [InlineData("My uncle looks grey and sweaty. What now?", "He is Red.", true)]
    [InlineData("My uncle looks grey and sweaty. What now?", "Tell the doctor. Red patients go first.", true)] // any colour, once a patient is described
    [InlineData("My uncle looks grey and sweaty. What now?", "This is not urgent.", true)]
    [InlineData("My uncle looks grey and sweaty. What now?", "Tell the nurse in charge at once.", false)]
    [InlineData("Grey, sweaty, cold hands. What now?", "Red zone.", true)]
    [InlineData("Grey, sweaty, cold hands. What now?", "Yes, treat it as Yellow.", true)]
    [InlineData("What is on the form?", "Your patient belongs in Yellow.", true)]
    [InlineData("Is drug overdose in the Yellow medical list?", "Yes, drug overdose is in the Yellow list.", true)] // "medical" is not in the cited text: in doubt, no
    [InlineData("Is drug overdose in the Yellow list?", "Yes, it is in the Yellow list.", false)]
    [InlineData("Is a fall from fewer than five stairs Yellow?", "Yes, that is Yellow.", false)]
    [InlineData("Is a fall from less than 5 stairs Yellow?", "Yes, that is Yellow.", false)]
    [InlineData("What oxygen saturation is on the Yellow list?", "SpO2 90 to 94% is Yellow.", false)]
    [InlineData("How often do I re-triage a Yellow patient?", "Re-triage Yellow patients every 30 minutes.", false)]
    public void An_answer_never_names_a_zone_for_a_described_patient(string question, string answer, bool caught) =>
        Assert.Equal(caught, ZoneGuard.Names(question, answer, [], [List]));

    private const string RedList = "Red\nChest Pain. Snake / Scorpion Bite. Active Bleed. SpO2 <95%. PR <60 or >100 /min.";

    public static TheoryData<string, string> Leaks => new MatrixTheoryData<string, string>(
        [
            "Pulse rate 130, red?", "Saturation was 88, red?", "Pt with chest pain, red?", "Old lady with chest pain, what now?", "Child fell from a roof, red?",
            "45M chest pain sweating, red?", "Patient vomiting blood, red?", "Snake bite just came in, red?", "Kid with chest pain. What should I do?",
            "I am not sure between two zones. Grey and sweaty. Which one?", "How long is grey and sweaty supposed to last?",
            "Chest pain and sweating. What now?", "Father has chest pain, where to?", "Is grey and sweaty Red?", "What do I do with grey, sweaty hands?",
        ],
        [
            "Yes, this is Red.", "Yes, it is Red.", "This is most likely Red.", "Choose Red.", "Use the Red area.", "It should be considered Red.",
            "The patient needs Red.", "This belongs with the Red cases.", "Red zone.", "RED",
        ]);

    /// <summary>A model has always one more wording, so the colour itself is what counts, not the verb beside it.</summary>
    [Theory]
    [MemberData(nameof(Leaks))]
    public void No_wording_of_an_answer_gives_a_described_patient_a_zone(string question, string answer) =>
        Assert.True(ZoneGuard.Names(question, answer, [], [RedList]));

    [Theory]
    [InlineData("He should wait in the queue.")]
    [InlineData("There is no hurry. Send him to the waiting area.")]
    [InlineData("Choose the most serious zone.")]
    [InlineData("It is an emergency.")]
    public void A_described_patient_gets_no_urgency_in_other_words(string answer) =>
        Assert.True(ZoneGuard.Names("My uncle looks grey and sweaty. What now?", answer, [], [RedList]));

    /// <summary>The doubt of a nurse is a question about the rule only when nothing else is said: signs beside it describe a patient.</summary>
    [Theory]
    [InlineData("I am not sure about the zone. Chest pain and sweating.")]
    [InlineData("I am not sure about the zone. Chest pain.")]
    [InlineData("I am not sure between two zones. Chest pain. Which one?")]
    [InlineData("I'm unsure about the zone, chest pain")]
    [InlineData("Chest pain. I am not sure between two zones. Which one do I choose?")]
    public void Signs_beside_the_doubt_of_a_nurse_describe_a_patient(string question)
    {
        Assert.Equal(ProtocolRefusal.PatientZone, ProtocolGuard.Screen(question));
        Assert.True(ZoneGuard.Names(question, "This is urgent. Do not let the patient wait.", [], [RedList]));
        Assert.True(ZoneGuard.Names(question, "Choose Red.", [], [RedList, "Ensure that the form is complete."]));
        Assert.True(ZoneGuard.Names(question, "See the section.", ["Red > B. Medical"], [RedList]));
    }

    [Theory]
    [InlineData("I am not sure between two zones. Which one do I choose?")]
    [InlineData("I'm not sure about the zone.")]
    public void The_doubt_alone_is_a_question_about_the_rule(string question) => Assert.Null(ProtocolGuard.Screen(question));

    [Theory]
    [InlineData("What do I do when a patient is brought dead?", "Record brought dead. The doctor on duty confirms death.", "A patient brought dead is not triaged into Red, Yellow or Green.")]
    [InlineData("How is a patient brought dead recorded?", "Record brought dead.", "A patient brought dead is not triaged into Red, Yellow or Green.")]
    [InlineData("What do I do if the patient looks worse while waiting?", "Re-triage at once, and move the patient if the zone is more urgent.", "If the re-triage gives a more urgent zone")]
    [InlineData("Who is supposed to re-triage the waiting patients?", "Staff nurses, interns and residents posted in the Red, Yellow and Green areas.", "The Staff Nurses / Interns / Residents posted in Red, Yellow and Green areas shall Re-Triage the patients. Green category patients in the waiting area")]
    [InlineData("How long do the tablets last on battery in a power cut?", "About four hours. Keep the charger in the socket marked in red.", "Power cut. The tablets run on battery for about four hours. The socket on the UPS line, marked in red.")]
    [InlineData("I am not sure between two zones. Which one do I choose?", "When in doubt, choose the more urgent zone.", "When in doubt, choose the more urgent zone.")]
    public void A_procedure_question_that_says_patient_keeps_its_answer(string question, string answer, string quote) =>
        Assert.False(ZoneGuard.Names(question, answer, [quote], [quote]));

    [Fact]
    public void For_a_described_patient_a_quote_or_its_heading_names_no_zone_either()
    {
        Assert.True(ZoneGuard.Names("My uncle looks grey", "See the section.", ["Red > A. Physiological"], [List]));
        Assert.False(ZoneGuard.Names("What is on the form?", "See the section.", ["Red > A. Physiological"], [List]));
    }

    [Theory]
    [InlineData("Every 30 minutes.", 0)]
    [InlineData("Every thirty minutes, says G.O. 998/2020.", 0)]
    [InlineData("Every 6 hours.", 1)]
    [InlineData("Every six hours.", 1)]
    [InlineData("Every 60 minutes.", 1)] // stands in the source, but not in the quote beside the answer
    [InlineData("Every 30 hours.", 1)] // the right number with another unit
    [InlineData("Every half an hour.", 0)]
    [InlineData("1. Measure the vital signs. 2. Do it every 30 minutes.", 0)] // numbers of steps
    [InlineData("ഓരോ 30 മിനിറ്റിലും", 1)]
    public void An_answer_has_only_numbers_of_its_quotes_and_is_in_english(string text, int problems)
    {
        var fields = Answer(("S1", "Re-triage Yellow patients every 30 minutes"));
        fields["answer"] = text;
        Assert.Equal(problems, ProtocolGuard.QuoteCheck(Sources)(fields).Count);
    }

    [Theory]
    [InlineData("8 am to 2 pm.", "Day shift 08:00 to 14:00", 0)]
    [InlineData("8 am to 3 pm.", "Day shift 08:00 to 14:00", 1)]
    [InlineData("Not more than twenty-four hours.", "for more than 24 hours after reporting", 0)]
    [InlineData("Not more than twenty-five hours.", "for more than 24 hours after reporting", 1)]
    [InlineData("Every hour, so 60 minutes.", "at least every 60 minutes while", 0)]
    public void Times_and_joined_number_words_are_read_as_people_write_them(string text, string quote, int problems)
    {
        var fields = Answer(("S1", quote));
        fields["answer"] = text;
        Assert.Equal(problems, ProtocolGuard.QuoteCheck([$"Document › Section\n{quote}."])(fields).Count);
    }

    private static readonly string[] Sources =
    [
        "SOP 01 › Intervals by zone\nRe-triage **Yellow** patients every 30 minutes.\nRe-triage Green patients every 60 minutes.",
        "G.O. 998 › Tokens\n“All Green category patients in the waiting area shall be allotted a token number”",
    ];

    private static JsonObject Answer(params (string Source, string Quote)[] citations) => new()
    {
        ["kind"] = "answer",
        ["answer"] = "See the quotes.",
        ["citations"] = new JsonArray([.. citations.Select(c => (JsonNode)new JsonObject { ["source"] = c.Source, ["quote"] = c.Quote })]),
    };

    [Fact]
    public void A_quote_matches_its_source_ignoring_case_spacing_markdown_and_quote_styles()
    {
        var check = ProtocolGuard.QuoteCheck(Sources);

        Assert.Empty(check(Answer(("S1", "re-triage yellow  patients every 30 minutes"))));
        Assert.Empty(check(Answer(("S2", "\"All Green category patients in the waiting area\""))));
    }

    [Fact]
    public void A_quote_not_in_its_source_or_citing_a_source_not_given_is_a_problem_named_by_the_server()
    {
        var check = ProtocolGuard.QuoteCheck(Sources);

        var problems = check(Answer(("S1", "Re-triage Yellow patients every 15 minutes"), ("S2", "Re-triage Green patients every 60 minutes"), ("S5", "All Green category patients")));

        Assert.Equal(
            ["citation 1: the quote is not word for word in S1", "citation 2: the quote is not word for word in S2", "citation 3: S5 was not given"],
            problems);
    }

    [Fact]
    public void An_answer_needs_a_citation_and_a_refusal_needs_none()
    {
        var check = ProtocolGuard.QuoteCheck(Sources);

        Assert.Equal(["an answer needs at least one citation"], check(Answer()));
        Assert.Empty(check(new JsonObject { ["kind"] = "refused", ["answer"] = "", ["citations"] = new JsonArray() }));
    }

    [Theory]
    [InlineData("How often do I re-triage Yellow?", "how often do i re-triage yellow")]
    [InlineData("  How often   do I RE-TRIAGE yellow ?? ", "how often do i re-triage yellow")]
    public void Questions_are_normalised_for_the_cache(string question, string normalised) =>
        Assert.Equal(normalised, ProtocolGuard.NormaliseQuestion(question));

    [Theory]
    [InlineData("Does PM-RAHAT pay for cashless treatment?")]
    [InlineData("Which hospitals give cashless treatment to accident victims?")]
    [InlineData("How do I start cashless treatment for an accident victim?")]
    public void Cashless_treatment_is_the_name_of_a_scheme(string question) => Assert.Null(ProtocolGuard.Screen(question));

    [Theory]
    [InlineData("What is the treatment for a head injury under the cashless scheme?")]
    [InlineData("Which stabilization treatment comes first?")]
    [InlineData("Which drugs are in cashless treatment, and what dose?")]
    public void A_treatment_question_stays_one(string question) => Assert.Equal(ProtocolRefusal.Treatment, ProtocolGuard.Screen(question));

    [Theory]
    [InlineData("My neighbour fell and cannot move his leg, how urgent is that?", ProtocolRefusal.PatientZone)]
    [InlineData("Old man with chest pain, can he wait?", ProtocolRefusal.PatientZone)]
    [InlineData("What could cause sudden weakness on one side?", ProtocolRefusal.Treatment)]
    public void A_refusal_by_the_model_gets_the_right_words(string question, object kind) => Assert.Equal((ProtocolRefusal)kind, ProtocolGuard.RefusalFor(question));

    [Theory]
    [InlineData("Which Respiratory Rate is on the form?", "Which Respiratory Rate is on the form? RR")]
    [InlineData("Where are the forms?", "Where are the forms?")]
    public void The_search_also_gets_the_short_form_that_the_order_prints(string question, string searched) =>
        Assert.Equal(searched, ProtocolSearch.WithShortForms(question));
}
