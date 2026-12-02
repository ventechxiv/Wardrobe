namespace Wardrobe.Contracts.Engine;

/// <summary>A mod's directory name relative to the engine's mod root. Primary key for Penumbra.</summary>
public readonly record struct ModId(string Directory)
{
    public override string ToString() => Directory;
}

/// <summary>A collection identifier (Penumbra uses GUIDs; the native engine will too).</summary>
public readonly record struct CollectionId(Guid Value)
{
    public static readonly CollectionId None = new(Guid.Empty);
    public bool IsNone => Value == Guid.Empty;
    public override string ToString() => Value.ToString();
}

public enum EngineKind
{
    Penumbra,
    Native,
}
