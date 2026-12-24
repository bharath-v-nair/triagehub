using System.Text.Json.Nodes;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Data;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests.Data;

/// <summary>The gateway check of a drafted query (ADR 0032): the guard, no masked identifier, no word copied from the question.</summary>
public class DraftCheckTests
{
    private static readonly string Prompt = PromptCatalog.Embedded.Active(AiFeatures.DataAssistant).Text;

    private static (IReadOnlyList<string> Problems, string? Code) Check(string question, string sql, string kind = "sql")
    {
        var check = new DraftCheck(question, Prompt);
        var problems = check.Problems(new JsonObject { ["kind"] = kind, ["sql"] = sql, ["explanation"] = "Counts." });
        return (problems, check.Code);
    }

    private const string ByZone = "select zone, count(*) as patients from analytics.visit where mode_of_arrival = 'ambulance' and day >= '2026-09-01' group by zone";

    [Fact]
    public void A_query_the_guard_allows_with_the_prompts_own_values_passes()
    {
        var (problems, code) = Check("How many ambulance patients per zone since 2026-09-01?", ByZone);
        Assert.Empty(problems);
        Assert.Equal("allowed", code);
        Assert.Empty(Check("Average minutes between arrival and triage, by zone, in order?",
            "select zone, avg(triage_minutes) as average_minutes, count(*) as patients from analytics.visit where pilot_week between 1 and 4 group by zone order by zone").Problems);
        Assert.Empty(Check("weekend against weekday?",
            "select case when extract(isodow from day) > 5 then 'weekend' else 'weekday' end as part, count(*) as patients from analytics.visit group by 1").Problems);
    }

    [Fact]
    public void The_days_of_the_week_are_labels_a_query_may_use() =>
        Assert.Empty(Check("How many patients came on Saturday and on Sunday?",
            "select case when extract(isodow from day) = 6 then 'saturday' else 'sunday' end as weekday, count(*) as patients from analytics.visit where extract(isodow from day) > 5 group by 1").Problems);

    [Theory]
    [InlineData("drop it", "drop table analytics.visit", "not_select")]
    [InlineData("Mr. Rajan's visits", "select count(*) as patients from analytics.visit where zone = '[NAME_1]'", DraftCheck.Placeholder)]
    [InlineData("visits by Plantedname", "select count(*) as patients from analytics.visit where zone = 'plantedname'", DraftCheck.QuestionText)]
    [InlineData("visits by രാജൻ", "select count(*) as patients from analytics.visit where zone like '%രാജൻ%'", DraftCheck.QuestionText)]
    [InlineData("visits of 7712345", "select count(*) as patients from analytics.visit where zone = '7712345'", DraftCheck.QuestionText)]
    [InlineData("visits by Plantedname", "select count(*) as patients, 1 as plantedname from analytics.visit", DraftCheck.QuestionText)]
    [InlineData("visits by Plantedname", "select count(*) as patients, 1 as v_plantedname from analytics.visit", DraftCheck.QuestionText)]
    [InlineData("visits of 7712345", "select count(*) as patients from analytics.visit where arrival_hour = 7712345", DraftCheck.QuestionText)]
    public void A_blocked_draft_reports_only_its_code(string question, string sql, string code)
    {
        var (problems, actual) = Check(question, sql);
        Assert.Equal(code, actual);
        Assert.Equal([$"the query was blocked with code {code}"], problems);
    }

    [Fact]
    public void Cannot_answer_has_no_query_to_check()
    {
        var (problems, code) = Check("What is the weather?", "", "cannot_answer");
        Assert.Empty(problems);
        Assert.Null(code);
    }

    [Theory]
    [InlineData("select day, count(*) as patients from analytics.visit group by day order by day", true)]
    [InlineData("select day, count(*) as patients from analytics.visit group by day", false)]
    [InlineData("select percentile_cont(0.5) within group (order by triage_minutes) as m, count(*) as patients from analytics.visit", false)]
    public void The_guard_says_whether_the_rows_have_an_order(string sql, bool ordered) => Assert.Equal(ordered, SqlGuard.Check(sql).Ordered);
}
