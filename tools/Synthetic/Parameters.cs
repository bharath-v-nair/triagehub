using System.Globalization;
using YamlDotNet.RepresentationModel;

namespace TriageHub.Synthetic;

/// <summary>A generation window: whole days ending on <see cref="EndDate"/>, the last <see cref="Hours"/> before "now", or from <see cref="StartDate"/> to yesterday.</summary>
/// <param name="StartDate">Whole days from this one up to yesterday, whatever "now" is (the study profile); then no Days or Hours.</param>
/// <param name="History">Also write the stepped-wedge schedule and the daily rollups of the closed trial days (S8).</param>
public sealed record Profile(string Name, int? Days, int? Hours, double Scale, DateOnly? EndDate, int? Sites, bool History = false, DateOnly? StartDate = null);

/// <summary>
/// The labelled parameter file (ADR 0008). A number is either a scalar or <c>{ value, label }</c>; a mix is a map of
/// weights with one <c>label</c> key. Every label is listed by <see cref="Labels"/> for the data sources page.
/// </summary>
public sealed class Parameters
{
    private readonly YamlMappingNode _root;
    private readonly string _yaml;

    public Parameters(string yaml)
    {
        _yaml = yaml;
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        _root = (YamlMappingNode)stream.Documents[0].RootNode;
    }

    public static Parameters Load(string? path = null) =>
        new(File.ReadAllText(path ?? Path.Combine(AppContext.BaseDirectory, "parameters.yaml")));

    public double Number(params string[] path) => Parse(Value(Node(path)));

    public double[] Numbers(params string[] path) =>
        [.. ((YamlSequenceNode)((YamlMappingNode)Node(path))["value"]).Select(n => Parse(n))];

    /// <summary>The same parameters with one number changed, such as a trial with no effect.</summary>
    public Parameters With(double value, params string[] path)
    {
        var changed = new Parameters(_yaml);
        ((YamlScalarNode)Value(changed.Node(path))).Value = value.ToString(CultureInfo.InvariantCulture);
        return changed;
    }

    public string Text(params string[] path) => ((YamlScalarNode)Node(path)).Value!;

    /// <summary>The weights of a mix in file order, without its label.</summary>
    public IReadOnlyList<(string Key, double Weight)> Mix(params string[] path) =>
        [.. ((YamlMappingNode)Node(path)).Children
            .Where(c => Key(c.Key) != "label" && c.Value is YamlScalarNode)
            .Select(c => (Key(c.Key), Parse(c.Value)))];

    public IReadOnlyList<(string Code, double PerDay)> Sites =>
        [.. ((YamlSequenceNode)_root["sites"]).Cast<YamlMappingNode>().Select(s => (Key(s["code"]), Parse(Value(s["perDay"]))))];

    public Profile Profile(string name)
    {
        var node = (YamlMappingNode)Node("profiles", name);
        string? Get(string key) => node.Children.TryGetValue(key, out var v) ? Key(v) : null;
        int? Int(string key) => Get(key) is { } s ? int.Parse(s, CultureInfo.InvariantCulture) : null;
        return new(name, Int("days"), Int("hours"), Parse(node["scale"]), Get("endDate") is { } d ? DateOnly.Parse(d, CultureInfo.InvariantCulture) : null, Int("sites"),
            Get("history") == "true", Get("startDate") is { } start ? DateOnly.Parse(start, CultureInfo.InvariantCulture) : null);
    }

    /// <summary>Every labelled number, as <c>path → label</c>, in file order.</summary>
    public IReadOnlyList<(string Path, string Label)> Labels()
    {
        var labels = new List<(string, string)>();
        void Walk(YamlNode node, string path)
        {
            if (node is YamlMappingNode map)
            {
                if (map.Children.TryGetValue("label", out var label))
                {
                    labels.Add((path, Key(label)));
                }

                foreach (var (key, child) in map.Children)
                {
                    Walk(child, path.Length == 0 ? Key(key) : $"{path}.{Key(key)}");
                }
            }
            else if (node is YamlSequenceNode list)
            {
                var i = 0;
                foreach (var child in list)
                {
                    Walk(child, $"{path}[{i++}]");
                }
            }
        }

        Walk(_root, "");
        return labels;
    }

    private YamlNode Node(params string[] path) => path.Aggregate((YamlNode)_root, (node, key) => ((YamlMappingNode)node)[key]);

    private static YamlNode Value(YamlNode node) => node is YamlMappingNode map ? map["value"] : node;

    private static string Key(YamlNode node) => ((YamlScalarNode)node).Value!;

    private static double Parse(YamlNode node) => double.Parse(Key(node), CultureInfo.InvariantCulture);
}
