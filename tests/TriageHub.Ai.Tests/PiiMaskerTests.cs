using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

/// <summary>Planted identifiers (all invented) must never survive masking, and must come back after unmasking.</summary>
public class PiiMaskerTests
{
    private static readonly KnownIdentifiers Patient = new(
        Names: ["Lakshmi Amma Testcase", "Ravi Planted"],
        Phones: ["9847000111"],
        Uhids: ["TVM-ZZ-0099"]);

    [Fact]
    public void Known_names_phones_and_uhids_are_replaced_by_placeholders()
    {
        var masked = PiiMasker.Mask("Lakshmi Amma Testcase, UHID TVM-ZZ-0099, son Ravi Planted on 98470 00111. Pulse 112.", Patient);

        Assert.DoesNotContain("Lakshmi", masked.Text);
        Assert.DoesNotContain("Ravi", masked.Text);
        Assert.DoesNotContain("TVM-ZZ-0099", masked.Text);
        Assert.DoesNotContain("00111", masked.Text);
        Assert.Contains("[NAME_1]", masked.Text);
        Assert.Contains("[UHID_1]", masked.Text);
        Assert.Contains("[PHONE_1]", masked.Text);
        Assert.Contains("Pulse 112", masked.Text);
    }

    [Fact]
    public void A_single_part_of_a_known_name_is_masked_too()
    {
        var masked = PiiMasker.Mask("lakshmi says chest pain since morning; testcase family present", Patient);

        Assert.DoesNotContain("lakshmi", masked.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("testcase", masked.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("chest pain since morning", masked.Text);
    }

    [Theory]
    [InlineData("How long can a patient stay in the emergency department?")]
    [InlineData("Can a patient in red be moved to the ward?")]
    [InlineData("What happens when a patient waits more than an hour?")]
    [InlineData("Can a patient Green on arrival wait outside?")]
    public void Protocol_questions_about_a_patient_in_general_are_left_as_they_are(string question) =>
        Assert.Equal(question, PiiMasker.Mask(question, KnownIdentifiers.None).Text);

    [Theory]
    [InlineData("Mr Green came back with chest pain", "Green")]
    [InlineData("Mrs Black is waiting in the red zone", "Black")]
    [InlineData("Mr Red Token stays in yellow", "Token")]
    public void A_surname_that_is_a_colour_or_zone_word_is_still_masked_after_a_title(string text, string surname) =>
        Assert.DoesNotContain(surname, PiiMasker.Mask(text, KnownIdentifiers.None).Text, StringComparison.Ordinal);

    [Fact]
    public void A_name_after_patient_is_still_masked() =>
        Assert.DoesNotContain("Plantedname", PiiMasker.Mask("patient Joseph Plantedname stays in red", KnownIdentifiers.None).Text, StringComparison.Ordinal);

    [Theory]
    [InlineData("call back on +91 98470 12345 please", "98470")]
    [InlineData("phone 9847012345", "9847012345")]
    [InlineData("landline-free 09847012345", "9847012345")]
    [InlineData("mail planted.person@example.com", "planted.person")]
    [InlineData("aadhaar 1234 5678 9012", "5678")]
    [InlineData("old card S07-2026-004512 seen", "004512")]
    [InlineData("brought by Mr. Planted Bystander from the bus stand", "Bystander")]
    [InlineData("Smt Kamala Plantedname, conscious", "Plantedname")]
    [InlineData("my name is Joseph Plantedson", "Plantedson")]
    [InlineData("number 984 700 0111", "700")]
    [InlineData("number 98 47 00 01 11 ok", "01 11")]
    [InlineData("number 9847-000-111", "000-111")]
    [InlineData("number +91 9847 000 111", "9847")]
    [InlineData("number (98470)00111", "00111")]
    [InlineData("number 98470.00111", "00111")]
    [InlineData("landline 0471 2345678", "2345678")]
    [InlineData("phone 9847012345 98 percent", "9847012345")]
    [InlineData("son's phone nine eight four seven zero one two three four five", "four seven zero")]
    [InlineData("mr. ravi plantedkumar came at 10", "plantedkumar")]
    [InlineData("his name is Ravi Plantedkumar", "Plantedkumar")]
    [InlineData("patient ravi plantedkumar pulse 112", "plantedkumar")]
    [InlineData("brought by wife of joseph plantedson", "plantedson")]
    public void Identifiers_found_only_by_shape_in_free_text_are_masked(string text, string planted)
    {
        var masked = PiiMasker.Mask(text, KnownIdentifiers.None);

        Assert.DoesNotContain(planted, masked.Text);
        Assert.Matches(@"\[(NAME|PHONE|EMAIL|ID|UHID)_\d+\]", masked.Text);
    }

    [Theory]
    [InlineData("BP 140/90, pulse 112, RR 24, SpO2 91%, temp 38.4, GCS 15, GRBS 210")]
    [InlineData("BP one forty by ninety, heart rate 52")]
    [InlineData("fell from 3 metres at 10:45, pain score 8/10")]
    [InlineData("BP140-90 HR-1120 SpO2-98 recorded")]
    [InlineData("patient is drowsy, GCS 12, called back again")]
    public void Vital_signs_and_times_are_never_masked(string text)
    {
        var masked = PiiMasker.Mask(text, Patient);

        Assert.Equal(text, masked.Text);
        Assert.Empty(masked.Placeholders);
    }

    [Fact]
    public void The_same_value_gets_the_same_placeholder_and_different_values_get_different_ones()
    {
        var masked = PiiMasker.Mask("Ravi Planted called 9847012345, then Ravi Planted called 9847099999", KnownIdentifiers.None with { Names = ["Ravi Planted"] });

        Assert.Equal(2, masked.Text.Split("[NAME_1]").Length - 1);
        Assert.Contains("[PHONE_1]", masked.Text);
        Assert.Contains("[PHONE_2]", masked.Text);
    }

    [Fact]
    public void Unmasking_restores_the_original_values_for_this_call_only()
    {
        var masked = PiiMasker.Mask("Ravi Planted on 9847012345", KnownIdentifiers.None with { Names = ["Ravi Planted"] });

        Assert.Equal("Name: Ravi Planted, phone 9847012345", masked.Unmask("Name: [NAME_1], phone [PHONE_1]"));

        var other = PiiMasker.Mask("nothing to hide", KnownIdentifiers.None);
        Assert.Equal("Name: [NAME_1]", other.Unmask("Name: [NAME_1]"));
    }

    [Fact]
    public void Placeholders_the_model_invents_are_left_as_they_are()
    {
        var masked = PiiMasker.Mask("Ravi Planted", KnownIdentifiers.None with { Names = ["Ravi Planted"] });

        Assert.Equal("[NAME_1] and [NAME_7]", masked.Unmask("[NAME_1] and [NAME_7]").Replace("Ravi Planted", "[NAME_1]"));
    }

    [Fact]
    public void A_known_name_that_is_a_placeholder_word_does_not_break_placeholders()
    {
        var masked = PiiMasker.Mask("Name Planted on 9847012345", KnownIdentifiers.None with { Names = ["Name Planted", "Phone"] });

        Assert.Equal("[NAME_1] on [PHONE_1]", masked.Text);
        Assert.Equal("Name Planted on 9847012345", masked.Unmask(masked.Text));
    }

    [Fact]
    public void Masking_is_stable_so_the_same_input_hashes_the_same()
    {
        var a = PiiMasker.Mask("Smt Kamala Plantedname on 9847012345", Patient);
        var b = PiiMasker.Mask("Smt Kamala Plantedname on 9847012345", Patient);

        Assert.Equal(a.Text, b.Text);
    }
}
