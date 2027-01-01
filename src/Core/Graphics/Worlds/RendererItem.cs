using System.Numerics;
using Magic.Ecs;
using Magic.Resources.Components;

namespace Magic.Graphics.Worlds;

/// <summary>
/// One renderer of the world: its entity, where it is, and what it draws.
/// </summary>
internal readonly record struct RendererItem(Entity Entity, Matrix4x4 WorldFromLocal, Renderer Renderer);
