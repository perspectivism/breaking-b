using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>A HCPCS code or modifier in one release. Descriptions stay apart (CODE-05); one the file leaves blank, or that may be licensed, is null.</summary>
public sealed record CodeEntry
{
    public required string Code { get; init; }

    public string? ShortDescription { get; init; }

    public string? LongDescription { get; init; }

    /// <summary>CMS's own label, or null when it publishes none (CODE-06). It decides no amount.</summary>
    public string? Coverage { get; init; }

    public string? Pricing { get; init; }

    public string? MultiplePricing { get; init; }

    /// <summary>The first day it may be used.</summary>
    public DateOnly Added { get; init; }

    /// <summary>The last day it may be used, when one is set.</summary>
    public DateOnly? LastDay { get; init; }

    public FileRow? Row { get; init; }

    public CodeValidity On(DateOnly day) =>
        day < Added ? CodeValidity.NotYet : day > LastDay ? CodeValidity.Ended : CodeValidity.Valid;
}

public enum CodeValidity
{
    Valid,

    /// <summary>The code starts after the date.</summary>
    NotYet,

    /// <summary>The code ended before the date.</summary>
    Ended,

    /// <summary>The code set does not list it.</summary>
    Unknown,
}

/// <summary>The codes and modifiers of one HCPCS release.</summary>
public sealed class CodeSet(IEnumerable<CodeEntry> codes, IEnumerable<CodeEntry> modifiers)
{
    public FrozenDictionary<string, CodeEntry> Codes { get; } = codes.ToFrozenDictionary(c => c.Code);

    public FrozenDictionary<string, CodeEntry> Modifiers { get; } = modifiers.ToFrozenDictionary(m => m.Code);

    /// <summary>Whether the code may be used on the date of service (CODE-04).</summary>
    public CodeValidity Check(string code, DateOnly day) => Codes.GetValueOrDefault(code)?.On(day) ?? CodeValidity.Unknown;

    /// <summary>Whether the modifier may be used on the date of service (MOD-01).</summary>
    public CodeValidity CheckModifier(string modifier, DateOnly day) => Modifiers.GetValueOrDefault(modifier)?.On(day) ?? CodeValidity.Unknown;
}
