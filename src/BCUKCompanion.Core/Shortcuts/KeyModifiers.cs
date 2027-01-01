namespace BCUKCompanion.Core.Shortcuts;

/// <summary>The modifier keys of a <see cref="KeyCombination"/>. The values are those of Windows' <c>RegisterHotKey</c>.</summary>
[Flags]
public enum KeyModifiers
{
    /// <summary>No modifier.</summary>
    None = 0,

    /// <summary>Either Alt key.</summary>
    Alt = 1,

    /// <summary>Either Ctrl key.</summary>
    Control = 2,

    /// <summary>Either Shift key.</summary>
    Shift = 4,

    /// <summary>Either Windows key.</summary>
    Windows = 8,
}
