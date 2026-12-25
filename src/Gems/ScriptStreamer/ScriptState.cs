using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Scripting;
using Magic.Utils;

namespace Magic.ScriptStreamer;

/// <summary>
/// The values of a copy of a script as JSON by name, both ways: out of a copy for a save, and into a copy from a file
/// or a save.
/// </summary>
/// <remarks>
/// A copy that is an <see cref="IScriptPropertyTable"/> reads and sets its own values. Of any other copy, it reads and
/// sets the members of the JSON contract of its class that can be read and set. Each is saved by
/// its camelCase name. A member that JSON cannot hold, that the class no longer has, or whose getter throws, goes to
/// the log one time. Game thread.
/// </remarks>
internal sealed class ScriptState(JsonDialect json)
{
    // The members that did not go into a save or come back out of one, as Class.member, each logged one time.
    private readonly HashSet<string> _logged = [with(StringComparer.Ordinal)];

    // The members of each script class by name, whatever the case of its first letter, found the first time a copy
    // of it is read or set.
    private readonly Dictionary<Type, Dictionary<string, Member>> _members = [];

    /// <summary>
    /// The state of <paramref name="script"/> as it is now, for a save.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a getter of the script throws, the member is left out and the save keeps the rest."
    )]
    public List<KeyValuePair<string, JsonElement>> Read(IScript script)
    {
        if (script is IScriptPropertyTable table)
            return [.. table.Read()];

        Type type = script.GetType();
        List<KeyValuePair<string, JsonElement>> state = [];

        foreach (Member member in GetMembers(type).Values)
        {
            object? value;
            try
            {
                value = member.Get(script);
            }
            catch (Exception exception)
            {
                if (IsFirst(type, member.Name))
                {
                    ProcessLog.One.Warn(
                        $"Script {type.Name}'s {member.Name} threw when the save read it, so it is left out: "
                            + exception.Message
                    );
                }

                continue;
            }

            Add(state, type, member, value);
        }

        return state;
    }

    /// <summary>
    /// Sets each value of <paramref name="values"/>, which a file or a save gives, on the member of
    /// <paramref name="script"/> of that name.
    /// </summary>
    /// <remarks>
    /// A value that the script has no member of that name for, or that the member's type cannot hold, goes to the log
    /// and is left out, so the rest of the script still runs.
    /// </remarks>
    public void Set(IReadOnlyList<KeyValuePair<string, JsonElement>> values, IScript script, Entity entity)
    {
        if (script is IScriptPropertyTable table)
        {
            table.Write(values);

            return;
        }

        Type type = script.GetType();
        Dictionary<string, Member> members = GetMembers(type);
        foreach ((string name, JsonElement value) in values)
        {
            if (!members.TryGetValue(name, out Member? member))
            {
                LogOnce(type, name, $"Script {type.Name} on {entity} has no settable {name}, so {value} is left out.");

                continue;
            }

            if (TryRead(type, name, value, member.Type, out object? held))
                member.Set(script, held);
        }
    }

    // The members of the script class type that a save keeps: found the first time, and the same
    // ones for every copy after.
    private Dictionary<string, Member> GetMembers(Type type)
    {
        if (_members.TryGetValue(type, out Dictionary<string, Member>? found))
            return found;

        Dictionary<string, Member> members = [with(StringComparer.OrdinalIgnoreCase)];
        Result<JsonTypeInfo> contract = json.FindContract(type);
        foreach (JsonPropertyInfo member in contract.Ok ? contract.Value.Properties : [])
        {
            string name = JsonNamingPolicy.CamelCase.ConvertName(member.Name);
            if (member is { Get: { } get, Set: { } set })
                members.TryAdd(name, new Member(name, member.PropertyType, get, set));
        }

        if (!contract.Ok)
        {
            ProcessLog.One.Error(
                $"Script {type.Name} has no JSON contract, so a save keeps none of its values and a file sets none of "
                    + $"them. List {type.Name} in the [JsonSerializable] list of its assembly: "
                    + contract.Error
            );
        }

        _members.Add(type, members);

        return members;
    }

    // Adds value, the value of member of type, to
    // state as JSON; one that JSON cannot hold goes to the log one time and is left out.
    private void Add(List<KeyValuePair<string, JsonElement>> state, Type type, Member member, object? value)
    {
        string name = member.Name;
        Result<JsonElement> written = json.Write(value, member.Type);
        if (written.Ok)
        {
            state.Add(KeyValuePair.Create(name, written.Value));

            return;
        }

        LogOnce(
            type,
            name,
            $"Script {type.Name}'s {name} is not saved, so a copy from the save starts over without it: {written.Error}"
        );
    }

    // Reads held, the saved member name of type, as
    // memberType; false, logged one time, when it no longer fits.
    private bool TryRead(Type type, string name, JsonElement held, Type memberType, out object? value)
    {
        // A reference that the copy held none of: what it is set back to.
        if (held.ValueKind == JsonValueKind.Null && !memberType.IsValueType)
        {
            value = null;

            return true;
        }

        Result<object> read = json.Read(held, memberType);
        if (read.Ok)
        {
            value = read.Value;

            return true;
        }

        LogOnce(type, name, $"Script {type.Name} cannot read {held} as its {name}: {read.Error}");
        value = null;

        return false;
    }

    // Logs message about the member name of type, the first
    // time only, as the hook that finds it runs each save or each start.
    private void LogOnce(Type type, string name, string message)
    {
        if (IsFirst(type, name))
            ProcessLog.One.Error(message);
    }

    // Whether the member name of type is told of for the first time.
    private bool IsFirst(Type type, string name) => _logged.Add($"{type.FullName}.{name}");

    // A member that a save keeps: the name it is saved as, the type it holds, and how to read and set it on a copy.
    private sealed record Member(string Name, Type Type, Func<object, object?> Get, Action<object, object?> Set);
}
