using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Numerics;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Resources.Components;
using Magic.Utils;
using static Magic.AssimpModelImporter.aiPostProcessSteps;
using static Magic.AssimpModelImporter.assimp;

namespace Magic.AssimpModelImporter;

/// <summary>
/// Reads FBX, glTF and OBJ files through assimp into <see cref="Model"/>s, with one mesh per material slot.
/// </summary>
/// <remarks>
/// It flattens every node's meshes into the model's frame, triangulates them, and adds normals and tangents. The slots
/// are in the order that the file first uses its materials.
/// </remarks>
internal sealed unsafe class Importer : IAssetImporter<Model>
{
    // The steps that bring a file into the engine's frame: left-handed, clockwise triangles, metres, node transforms
    // applied. The import relies on them for a mesh of only triangles, each with normals.
    private const uint Steps = (uint)(
        aiProcess_Triangulate
        | aiProcess_GenSmoothNormals
        | aiProcess_CalcTangentSpace
        | aiProcess_JoinIdenticalVertices
        | aiProcess_ImproveCacheLocality
        | aiProcess_SortByPType
        | aiProcess_PreTransformVertices
        | aiProcess_GlobalScale
        | aiProcess_MakeLeftHanded
        | aiProcess_FlipWindingOrder
        | aiProcess_FlipUVs
    );

    // How many metres of a mesh without texture coordinates one tile of its material covers.
    private const float PlanarUvMetres = 4;

    // Process-wide, as the text of the library that it guards is.
    private static readonly Lock _reads = new();

    internal Importer() { }

    public ImmutableArray<string> Extensions { get; } = [".fbx", ".glb", ".gltf", ".obj"];

    public int Version => 1;

    public Task<Result<Model>> ImportAsync(
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => Task.FromResult(Import(file));

    // Imports every triangle mesh of the file as one Mesh per material slot, in the order that the file
    // first uses its materials.
    // A file with more than MaterialSlots.Capacity materials is refused.
    private static Result<Model> Import(AssetFile file)
    {
        // Read the scene
        Vector3 origin = file.Import<ModelImport>().Origin;
        ReadOnlySpan<byte> bytes = file.Bytes.Span;

        // The library refuses an empty file with no reason of its own, which leaves the reason of the file before.
        if (bytes.IsEmpty)
            return Result.Failure("the file is empty.");

        // The library keeps the reason of its last failure in one text for the whole process, and each failed read
        // writes it with no lock. So one file is read at a time, and its reason is read before the next read starts.
        aiScene* scene;
        string? reason = null;
        fixed (byte* data = bytes)
        fixed (byte* hintPointer = CString.ToBytes(Path.GetExtension(file.Path)[1..]))
        {
            lock (_reads)
            {
                scene = aiImportFileFromMemory(data, (uint)bytes.Length, Steps, hintPointer);
                if (scene == null)
                    reason = CString.Read(aiGetErrorString());
            }
        }

        if (reason is not null)
            return Result.Failure(reason);

        try
        {
            // Gather each material's triangles into its slot
            List<(uint Material, List<Vertex> Vertices, List<uint> Indices)> slots = [];
            for (uint i = 0; i < scene->mNumMeshes; i++)
            {
                aiMesh* mesh = scene->mMeshes[i];
                if ((mesh->mPrimitiveTypes & (uint)aiPrimitiveType.aiPrimitiveType_TRIANGLE) == 0)
                    continue;

                uint material = mesh->mMaterialIndex;
                int slot = slots.FindIndex(held => held.Material == material);
                if (slot < 0)
                {
                    slot = slots.Count;
                    slots.Add((material, [], []));
                }

                AppendMesh(mesh, origin, slots[slot].Vertices, slots[slot].Indices);
            }

            if (slots.Count > MaterialSlots.Capacity)
            {
                return Result.Failure(
                    $"it uses more than {MaterialSlots.Capacity} materials; a renderer has that many slots."
                );
            }

            if (slots.Count == 0)
                return Result.Failure("it holds no triangles.");

            // One mesh per slot
            ImmutableArray<Mesh> meshes =
            [
                .. slots.Select(
                    (held, slot) =>
                        new Mesh
                        {
                            Vertices = held.Vertices.ToArray(),
                            Indices = held.Indices.ToArray(),
                            MaterialSlot = slot,
                        }
                ),
            ];

            return Result.Success(new Model { Meshes = meshes, Origin = origin });
        }
        finally
        {
            aiReleaseImport(scene);
        }
    }

    private static void AppendMesh(aiMesh* mesh, Vector3 origin, List<Vertex> vertices, List<uint> indices)
    {
        uint first = (uint)vertices.Count;
        bool hasTangents = mesh->mTangents != null && mesh->mBitangents != null;
        bool hasUvs = mesh->mTextureCoords[0] != null;
        for (uint v = 0; v < mesh->mNumVertices; v++)
        {
            Vector3 position = ToVector(mesh->mVertices[v]);
            Vector3 normal = ToVector(mesh->mNormals[v]);

            // A mesh that brings no texture coordinates gets ones laid over it from above, so that a material tiles
            // over it: x and z give the uv, a tile to every PlanarUvMetres. The tangent runs along x, with the sign
            // that puts the v axis of a normal map along z.
            Vector2 uv = hasUvs
                ? new Vector2(mesh->mTextureCoords[0][v].x, mesh->mTextureCoords[0][v].y)
                : new Vector2(position.X, position.Z) / PlanarUvMetres;
            Vector4 tangent = new(Vector3.UnitX, -1);

            if (hasTangents)
            {
                Vector3 along = ToVector(mesh->mTangents[v]);
                Vector3 bitangent = ToVector(mesh->mBitangents[v]);
                tangent = new Vector4(along, Vector3.Dot(Vector3.Cross(normal, along), bitangent) < 0 ? -1 : 1);
            }

            vertices.Add(
                new Vertex
                {
                    Position = position - origin,
                    Normal = normal,
                    Tangent = tangent,
                    Uv = uv,
                }
            );
        }

        for (uint f = 0; f < mesh->mNumFaces; f++)
        {
            uint* face = mesh->mFaces[f].mIndices;
            indices.Add(first + face[0]);
            indices.Add(first + face[1]);
            indices.Add(first + face[2]);
        }
    }

    private static Vector3 ToVector(aiVector3D vector) => new(vector.x, vector.y, vector.z);
}
