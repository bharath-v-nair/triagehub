using TriageHub.Modules.Ai.Voice;

namespace TriageHub.Ai.Tests.Voice;

public class SpokenNumbersTests
{
    [Theory]
    [InlineData("98", "98")]
    [InlineData("98.6", "98.6")]
    [InlineData("൯൮", "98")]
    [InlineData("120/80", "120 80")]
    [InlineData("98%", "98")]
    [InlineData("88bpm", "88")]
    [InlineData("98 point 6", "98.6")]
    [InlineData("ninety eight", "98")]
    [InlineData("nine eight", "98")]
    [InlineData("ninety eight point six", "98.6")]
    [InlineData("one twenty over eighty", "120 80")]
    [InlineData("one twenty eighty", "120 80")]
    [InlineData("one twenty eight", "128")]
    [InlineData("one ten", "110")]
    [InlineData("one oh five", "105")]
    [InlineData("one two zero", "120")]
    [InlineData("a hundred and ten", "110")]
    [InlineData("two hundred forty", "240")]
    [InlineData("hundred", "100")]
    [InlineData("SpO2 97", "97")]
    [InlineData("1 20", "1 20")]
    [InlineData("തൊണ്ണൂറ്റെട്ട്", "98")]
    [InlineData("തൊണ്ണൂറ്റിയെട്ട്", "98")]
    [InlineData("തൊണ്ണൂറ്റി എട്ട്", "98")]
    [InlineData("തൊണ്ണൂറ്റെട്ടാണ്", "98")]
    [InlineData("ഇരുപത്തിരണ്ട്", "22")]
    [InlineData("ഇരുപത്തിയഞ്ച്", "25")]
    [InlineData("ഇരുപത്തഞ്ച്", "25")]
    [InlineData("എൺപത്", "80")]
    [InlineData("എണ്\u200dപത്", "80")]
    [InlineData("പതിനെട്ട്", "18")]
    [InlineData("നൂറ്റിയിരുപത്", "120")]
    [InlineData("നൂറ്റിരുപത്", "120")]
    [InlineData("നൂറ്റി ഇരുപത്", "120")]
    [InlineData("നൂറ്റിപ്പത്ത്", "110")]
    [InlineData("നൂറ്റിയമ്പത്", "150")]
    [InlineData("നൂറ്റിമുപ്പത്തഞ്ച്", "135")]
    [InlineData("ഇരുനൂറ്റി നാല്പത്", "240")]
    [InlineData("നൂറ്", "100")]
    [InlineData("നൂറു", "100")]
    [InlineData("മുപ്പത്തിയെട്ട് പോയിന്റ് അഞ്ച്", "38.5")]
    [InlineData("വേദന ഉണ്ട്", "")]
    [InlineData("1234567", "")]
    public void Reads_a_number_as_it_is_said(string text, string expected) =>
        Assert.Equal(expected, string.Join(' ', SpokenNumbers.Read(text).Where(t => t.Value is not null).Select(t => t.Value!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))));

    [Fact]
    public void Every_number_keeps_its_place_in_the_text()
    {
        const string text = "Pulse is ninety eight, BP one twenty over eighty";
        Assert.Equal(["ninety eight", "one twenty", "eighty"], SpokenNumbers.Read(text).Where(t => t.Value is not null).Select(t => text[t.Start..t.End]));
    }
}
