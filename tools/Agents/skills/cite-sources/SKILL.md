# Cite sources

Code names the source of each method and value that it takes from other work, with a link. The rule is in
[Ground rules](../../../../docs/CODE_STANDARDS.md#ground-rules).

1. **Find each source.** Code has a source when it implements a published or shipped method:
   - A paper or a talk.
   - A technique of another engine.
   - A reference implementation.

   A value has a source when you took it from one, such as a constant from a paper.
2. **Open the source.** Read it before you name it. Do not name a source from memory. Do not write a link that you
   did not open.
3. **Write the citation** where the reader finds the code:
   - For a type or a member, write it in the XML doc comment. The `<summary>` stays one sentence, so a citation that
     does not fit there goes in `<remarks>`.
   - For a block in a method, or a value, write it in the `//` comment above it.
4. **Give these four parts:**
   - The author or the project.
   - The title, or the file and the name of the thing in the source.
   - The version, the tag or the commit. For a paper or a talk, give the year.
   - The link. Link to the exact version: a tag or a commit, not a branch.

   ```csharp
   /// <remarks>
   /// After Bevy's <c>RenderAssets</c> (<c>crates/bevy_render/src/render_asset.rs</c>, Bevy v0.20.1,
   /// https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_render/src/render_asset.rs).
   /// </remarks>
   ```
5. **For a port,** also follow the port rule of the [Shader Standards](../../../../docs/SHADER_STANDARDS.md). List
   the source in the `THIRD-PARTY-NOTICES.md` of the gem.
6. **Keep the citation correct.** When the code moves to a newer version of its source, change the version and the
   link.
