namespace Magic.LevelsOfDetail;

/// <summary>
/// The levels of detail of a model's meshes after level 0, as <see cref="LevelsPreprocessor"/> makes them.
/// </summary>
/// <param name="Levels">Each level, by mesh and then from fine to coarse.</param>
/// <param name="Indices">The indices of all the levels, three for each triangle, into the vertices of their
/// mesh.</param>
internal sealed record ModelLevels(LevelRange[] Levels, uint[] Indices);
