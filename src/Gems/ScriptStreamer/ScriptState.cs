using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Scripting;
using Magic.Utils;

namespace Magic.ScriptStreamer;

/// <summary>
/// The values of a copy of a script as JSON by name, both ways: out of a copy for a save, and into a copy from a file or
/// a save.
/// </summary>
/// <remarks>
/// A copy that is an <see cref="IScriptPropertyTable"/> reads and sets its own values. Of any other copy, it reads and
/// sets the members of the JSON contract of its class that can be read and set. Each is saved by
/// its camelCase name. A member that JSON cannot hold, that the class no longer has, or whose getter throws, goes to
/// the log one time. Game thread.
/// </remarks>
internal sealed class ScriptState
{
    /// <summary>
    /// The members that did not go into a save or come back out of one, as <c>Class.member</c>, each logged one time.
    /// </summary>
    private readonly HashSet<string> _logged = [with(StringComparer.Ordinal)];

    /// <summary>
    /// The members of each script class by name, whatever the case of its first letter, found the first time a copy
    /// of it is read or set.
    /// </summary>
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
                    Log.Warn(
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
    public void Set(ScriptValues values, IScript script, Entity entity)
    {
        if (script is IScriptPropertyTable table)
        {
            table.Write(values);

            return;
        }

        Type type = script.GetType();
        Dictionary<string, Member> members = GetMembers(type);
        foreach ((string name, JsonElement value) in values.All)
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

    /// <summary>
    /// The members of the script class <paramref name="type"/> that a save keeps: found the first time, and the same
    /// ones for every copy after.
    /// </summary>
    private Dictionary<string, Member> GetMembers(Type type)
    {
        if (_members.TryGetValue(type, out Dictionary<string, Member>? found))
            return found;

        Dictionary<string, Member> members = [with(StringComparer.OrdinalIgnoreCase)];
        Result<JsonTypeInfo> contract = Json.FindContract(type);
        if (contract.Ok)
        {
            foreach (JsonPropertyInfo member in contract.Value.Properties)
            {
                string name = JsonNamingPolicy.CamelCase.ConvertName(member.Name);
                if (member is { Get: { } get, Set: { } set })
                    members.TryAdd(name, new Member(name, member.PropertyType, get, set));
            }
        }
        else
        {
            Log.Error(
                $"Script {type.Name} has no JSON contract, so a save keeps none of its values and a file sets none of "
                    + $"them. List {type.Name} in the [JsonSerializable] list of its assembly: "
                    + contract.Error
            );
        }

        _members.Add(type, members);

        return members;
    }

    /// <summary>
    /// Adds <paramref name="value"/>, the value of <paramref name="member"/> of <paramref name="type"/>, to
    /// <paramref name="state"/> as JSON; one that JSON cannot hold goes to the log one time and is left out.
    /// </summary>
    private void Add(List<KeyValuePair<string, JsonElement>> state, Type type, Member member, object? value)
    {
        string name = member.Name;
        Result<JsonElement> json = Json.Write(value, member.Type);
        if (json.Ok)
        {
            state.Add(KeyValuePair.Create(name, json.Value));

            return;
        }

        LogOnce(
            type,
            name,
            $"Script {type.Name}'s {name} is not saved, so a copy from the save starts over without it: {json.Error}"
        );
    }

    /// <summary>
    /// Reads <paramref name="json"/>, the saved member <paramref name="name"/> of <paramref name="type"/>, as
    /// <paramref name="memberType"/>; false, logged one time, when it no longer fits.
    /// </summary>
    private bool TryRead(Type type, string name, JsonElement json, Type memberType, out object? value)
    {
        // A reference that the copy held none of: what it is set back to.
        if (json.ValueKind == JsonValueKind.Null && !memberType.IsValueType)
        {
            value = null;

            return true;
        }

        Result<object> read = Json.Read(json, memberType);
        if (read.Ok)
        {
            value = read.Value;

            return true;
        }

        LogOnce(type, name, $"Script {type.Name} cannot read {json} as its {name}: {read.Error}");
        value = null;

        return false;
    }

    /// <summary>
    /// Logs <paramref name="message"/> about the member <paramref name="name"/> of <paramref name="type"/>, the first
    /// time only, as the hook that finds it runs each save or each start.
    /// </summary>
    private void LogOnce(Type type, string name, string message)
    {
        if (IsFirst(type, name))
            Log.Error(message);
    }

    /// <summary>
    /// Whether the member <paramref name="name"/> of <paramref name="type"/> is told of for the first time.
    /// </summary>
    private bool IsFirst(Type type, string name) => _logged.Add($"{type.FullName}.{name}");

    /// <summary>
    /// A member that a save keeps: the name it is saved as, the type it holds, and how to read and set it on a copy.
    /// </summary>
    private sealed record Member(string Name, Type Type, Func<object, object?> Get, Action<object, object?> Set);
}
