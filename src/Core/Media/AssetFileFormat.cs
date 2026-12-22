namespace Magic.Media;

/// <summary>
/// How Core reads an asset type's files itself, whatever their extension.
/// </summary>
internal enum AssetFileFormat : byte
{
    /// <summary>
    /// The file is the type as JSON, in Core's one dialect, with what its <c>.meta</c> sets over it.
    /// </summary>
    Json,

    /// <summary>
    /// The file is text, set as the type's <c>Text</c> string, with what its <c>.meta</c> sets beside it. The text is
    /// without a byte order mark.
    /// </summary>
    Text,
}
