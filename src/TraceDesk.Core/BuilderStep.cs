using System.Text.Json.Serialization;

namespace TraceDesk.Core;

[JsonConverter(typeof(JsonStringEnumConverter<BuilderTarget>))]
public enum BuilderTarget { Json, Header, Host, Path, Query, Body, Form }

[JsonConverter(typeof(JsonStringEnumConverter<BuilderOperation>))]
public enum BuilderOperation { Set, Add, Upsert, Remove, Rename, ReplaceFirst, ReplaceAll, RegexReplace, Append }

[JsonConverter(typeof(JsonStringEnumConverter<BuilderMode>))]
public enum BuilderMode { Always, All, Any }

[JsonConverter(typeof(JsonStringEnumConverter<BuilderSource>))]
public enum BuilderSource { Current, Message, Request, Item }

[JsonConverter(typeof(JsonStringEnumConverter<BuilderOperator>))]
public enum BuilderOperator { Equal, NotEqual, Greater, Less, GreaterOrEqual, LessOrEqual, Contains, Regex, Exists, Missing }

public sealed class BuilderStep
{
    public bool Enabled { get; set; } = true;
    public BuilderTarget Target { get; set; }
    public string Name { get; set; } = "";
    // Zero addresses all occurrences. Individual occurrences start at one.
    public int Occurrence { get; set; }
    public BuilderOperation Operation { get; set; }
    public string Value { get; set; } = "";
    public string ValueType { get; set; } = "String";
    public string Find { get; set; } = "";
    public BuilderMode Mode { get; set; }
    public List<BuilderCondition> Conditions { get; set; } = [];
    public BuilderCondition? Filter { get; set; }
}

public sealed class BuilderCondition
{
    public BuilderSource Source { get; set; }
    public BuilderTarget Target { get; set; }
    public string Name { get; set; } = "";
    public int Occurrence { get; set; }
    public BuilderOperator Operator { get; set; }
    public string Value { get; set; } = "";
    public string ValueType { get; set; } = "String";
}

public sealed record BuilderField(BuilderTarget Target, string Name, string Value, string ValueType, int Occurrence, int Depth);
public sealed record BuilderCheck(bool? Passed, string? Actual, string Reason);
public sealed record BuilderResult(string Status, string Reason, string? Before, string? After, IReadOnlyList<BuilderCheck> Checks)
{
    public int MatchedCount { get; init; }
    public int ChangedCount { get; init; }
    public int? FirstItemIndex { get; init; }
    // Positions selected by this operation, before subsequent operations run.
    // Empty outside the local preview. JSON indexes start at zero, pair occurrences at one.
    internal IReadOnlyList<int> Positions { get; init; } = [];
}
public sealed record BuilderPreview(Packet? Request, Packet? Response, Packet? BeforeRequest, Packet? BeforeResponse,
    IReadOnlyList<BuilderResult> RequestSteps, IReadOnlyList<BuilderResult> ResponseSteps);
