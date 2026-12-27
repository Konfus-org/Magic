namespace Magic.Projects;

/// <summary>
/// Marks a property of a gem's settings that the settings file does not keep: its value lasts only while the process
/// runs.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotSavedAttribute : Attribute;
