using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Magic.Ecs.Components;

namespace Magic.Ecs;

/// <summary>
/// Marks a struct as a component: plain unmanaged data in public fields, which an entity holds in the
/// <see cref="IEcs"/>.
/// </summary>
/// <remarks>
/// Other members give values that follow from the fields. Make a component with <c>new</c>, which gives the fields
/// their defaults. Do not use <c>default</c>, which sets every field to zero.
/// </remarks>
[JsonConverter(typeof(RunOnlyJsonConverter<IComponent>))]
[SuppressMessage(
    "Design",
    "CA1040:Avoid empty interfaces",
    Justification = "A marker: what makes a struct a component, which the ECS and the component JSON take."
)]
public interface IComponent;
