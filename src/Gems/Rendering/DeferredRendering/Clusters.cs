using System.Numerics;

namespace Magic.DeferredRendering;

/// <summary>
/// The clusters of a view and the lights in each: a port of the CPU path of Bevy's
/// <c>crates/bevy_light/src/cluster/assign.rs</c> (<c>assign_objects_to_clusters</c> and its helpers) and of
/// <c>Clusters</c> and <c>ClusterConfig</c> in <c>crates/bevy_light/src/cluster/mod.rs</c>, Bevy v0.20.1, MIT or
/// Apache-2.0 (THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// <para>
/// Changes from the source: the views are perspective and have no scale; the lights are the world's point, spot and
/// rect lights, with no render layers; the cluster config is Bevy's default (<c>FixedZ</c> of 4096 clusters in 24
/// slices, the first 5 m deep, the far z the farthest light's), with storage buffers, so it never resizes; and the
/// lists of the clusters are one list of pairs of a cluster and a light, in the order that Bevy adds them, which
/// <see cref="Write"/> sorts by cluster into the arrays that the GPU reads.
/// </para>
/// <para>
/// The work is in Bevy's view space, which looks along -Z: Magic's view z is turned around on the way in. Bevy's
/// column vectors are rows here, so Bevy's <c>m * v</c> is <c>Vector4.Transform(v, m)</c>. Render thread.
/// </para>
/// </remarks>
internal sealed class Clusters
{
    private const uint TotalClusters = 4096;

    private const uint ZSlices = 24;

    private const float FirstSliceDepth = 5;

    private const float DefaultFarDepth = 1000;

    private static readonly Vector2 _half = new(0.5f);

    private static readonly Vector2 _halfNegativeY = new(0.5f, -0.5f);

    /// <summary>
    /// Bevy's view space from Magic's: z turned around.
    /// </summary>
    private static readonly Matrix4x4 _flipZ = Matrix4x4.CreateScale(1, 1, -1);

    private HalfSpace[] _xPlanes = [];

    private HalfSpace[] _yPlanes = [];

    private HalfSpace[] _zPlanes = [];

    private Sphere[] _clusterAabbSpheres = [];

    /// <summary>
    /// Whether each cluster has its bounding sphere in <see cref="_clusterAabbSpheres"/> this frame.
    /// </summary>
    private bool[] _hasClusterAabbSphere = [];

    private (uint Points, uint Spots, uint Rects)[] _counts = [];

    /// <summary>
    /// The lights in the view's frustum, in their order, with what the z slices need of each.
    /// </summary>
    private LightBounds[] _lightBounds = [];

    private int _lightBoundCount;

    /// <summary>
    /// The pairs of a cluster and a light of each z slice, the first of <see cref="_slicePairCounts"/>, in the order
    /// added: each cluster's lights come in the order of the lights, the point lights first, then the spot lights,
    /// then the rect lights.
    /// </summary>
    private (int Cluster, int Light)[][] _slicePairs = [];

    private int[] _slicePairCounts = [];

    /// <summary>
    /// The next index of each cluster's list in <see cref="Write"/>.
    /// </summary>
    private int[] _nextIndex = [];

    private float? _lastFrameFarthestZ;

    // The values of the frame that the z slices read on the workers.
    private float _farZ;

    private Vector2 _screenSize;

    private Matrix4x4 _viewFromClip;

    private Action<int>? _assignSlice;

    private Vector2 _tileSize;

    public UInt3 Dimensions { get; private set; }

    /// <summary>
    /// The cluster factors that the shader reads: xy the clusters per pixel, zw Bevy's
    /// <c>calculate_cluster_factors</c>.
    /// </summary>
    public Vector4 Factors { get; private set; }

    public int ClusterCount => (int)(Dimensions.X * Dimensions.Y * Dimensions.Z);

    /// <summary>
    /// How many light indices the clusters hold.
    /// </summary>
    public int IndexCount { get; private set; }

    /// <summary>
    /// Assigns each light of <paramref name="lights"/> to the clusters of the view that it reaches.
    /// </summary>
    /// <param name="viewFromWorld">Magic's view from the world, which looks along +Z.</param>
    /// <param name="clipFromView">Magic's projection, reversed and infinite, without the jitter.</param>
    /// <param name="screenSize">The pixels of the view.</param>
    /// <param name="frustum">The planes of the view's frustum in the world, facing in.</param>
    /// <param name="lights">The point lights, then the spot lights, then the rect lights.</param>
    /// <param name="hasAreaLightLuts">
    /// Whether the shading has the table of the rect lights. Without it, no cluster gets a rect light.
    /// </param>
    public void Assign(
        Matrix4x4 viewFromWorld,
        Matrix4x4 clipFromView,
        Vector2 screenSize,
        ReadOnlySpan<Vector4> frustum,
        ReadOnlySpan<GpuLight> lights,
        bool hasAreaLightLuts
    )
    {
        // Bevy's matrices: its view space looks along -Z.
        Matrix4x4 viewFromWorldBevy = viewFromWorld * _flipZ;
        Matrix4x4 clipFromViewBevy = _flipZ * clipFromView;
        Matrix4x4.Invert(clipFromViewBevy, out Matrix4x4 viewFromClip);

        UInt3 requested = DimensionsForScreenSize(screenSize);
        float farZ = _lastFrameFarthestZ ?? DefaultFarDepth;
        // NOTE: Ensure the far_z is at least as far as the first_depth_slice to avoid clustering problems.
        farZ = MathF.Max(farZ, FirstSliceDepth);
        Vector2 clusterFactors = CalculateClusterFactors(FirstSliceDepth, farZ, requested.Z);
        Update(screenSize, requested);
        UInt3 dimensions = Dimensions;
        Factors = new Vector4(
            dimensions.X / screenSize.X,
            dimensions.Y / screenSize.Y,
            clusterFactors.X,
            clusterFactors.Y
        );

        int clusterCount = ClusterCount;
        ResetForNewFrame(clusterCount, lights.Length);
        float farthestZ = 0;
        Vector4 viewFromWorldRow2 = new(
            viewFromWorldBevy.M13,
            viewFromWorldBevy.M23,
            viewFromWorldBevy.M33,
            viewFromWorldBevy.M43
        );

        // Calculate the x/y/z cluster frustum planes in view space
        EnsureLength(ref _xPlanes, (int)dimensions.X + 1);
        EnsureLength(ref _yPlanes, (int)dimensions.Y + 1);
        EnsureLength(ref _zPlanes, (int)dimensions.Z + 1);
        float xSlices = dimensions.X;
        for (uint x = 0; x <= dimensions.X; x++)
        {
            float xProportion = x / xSlices;
            float xPos = (xProportion * 2) - 1;
            Vector3 nb = ToVector3(ClipToView(viewFromClip, new Vector4(xPos, -1, 1, 1)));
            Vector3 nt = ToVector3(ClipToView(viewFromClip, new Vector4(xPos, 1, 1, 1)));
            Vector3 normal = Vector3.Cross(nb, nt);
            float d = Vector3.Dot(nb, normal);
            _xPlanes[x] = new HalfSpace(new Vector4(normal, d));
        }

        float ySlices = dimensions.Y;
        for (uint y = 0; y <= dimensions.Y; y++)
        {
            float yProportion = 1 - (y / ySlices);
            float yPos = (yProportion * 2) - 1;
            Vector3 nl = ToVector3(ClipToView(viewFromClip, new Vector4(-1, yPos, 1, 1)));
            Vector3 nr = ToVector3(ClipToView(viewFromClip, new Vector4(1, yPos, 1, 1)));
            Vector3 normal = Vector3.Cross(nr, nl);
            float d = Vector3.Dot(nr, normal);
            _yPlanes[y] = new HalfSpace(new Vector4(normal, d));
        }

        uint zSlices = dimensions.Z;
        for (uint z = 0; z <= zSlices; z++)
        {
            float viewZ = ZSliceToViewZ(FirstSliceDepth, farZ, zSlices, z);
            Vector3 normal = -Vector3.UnitZ;
            float d = viewZ * normal.Z;
            _zPlanes[z] = new HalfSpace(new Vector4(normal, d));
        }

        for (int light = 0; light < lights.Length; light++)
        {
            ref readonly GpuLight clusterableObject = ref lights[light];
            if (clusterableObject.IsRect && !hasAreaLightLuts)
                continue;

            float range = clusterableObject.Range;
            Sphere clusterableObjectSphere = new(clusterableObject.Position, range);

            // Check if the clusterable object is within the view frustum
            if (!IntersectsSphere(frustum, clusterableObjectSphere))
                continue;

            Vector3 centerView = Vector3.Transform(clusterableObjectSphere.Center, viewFromWorldBevy);

            // note: caching seems to be slower than calling twice for this aabb calculation
            (Vector3 aabbMin, Vector3 aabbMax) = ClusterSpaceClusterableObjectAabb(
                viewFromWorldBevy,
                clipFromViewBevy,
                clusterableObjectSphere
            );
            UInt3 minCluster = NdcPositionToCluster(dimensions, clusterFactors, aabbMin, aabbMin.Z);
            UInt3 maxCluster = NdcPositionToCluster(dimensions, clusterFactors, aabbMax, aabbMax.Z);
            (minCluster, maxCluster) = (UInt3.Min(minCluster, maxCluster), UInt3.Max(minCluster, maxCluster));

            // What follows is the Iterative Sphere Refinement algorithm from Just Cause 3
            // Persson et al, Practical Clustered Shading
            // http://newq.net/dl/pub/s2015_practical.pdf
            // NOTE: A sphere under perspective projection is no longer a sphere. It gets
            // stretched and warped, which prevents simpler algorithms from being correct
            // as they often assume that the widest part of the sphere under projection is the
            // center point on the axis of interest plus the radius, and that is not true!
            Sphere viewClusterableObjectSphere = new(centerView, clusterableObjectSphere.Radius);
            float thisObjectFarZ =
                -Vector4.Dot(viewFromWorldRow2, new Vector4(clusterableObjectSphere.Center, 1)) + range;
            farthestZ = MathF.Max(farthestZ, thisObjectFarZ);

            (Vector3 Direction, float Sin, float Cos)? spotLightDirSinCos = null;
            if (clusterableObject.IsSpot)
            {
                (float angleSin, float angleCos) = MathF.SinCos(clusterableObject.OuterAngle);
                // Bevy's transform.back() is the opposite of where the spot shines: the spot's direction turned around.
                Vector3 back = -clusterableObject.Direction;
                spotLightDirSinCos = (
                    Vector3.Normalize(Vector3.TransformNormal(back, viewFromWorldBevy)),
                    angleSin,
                    angleCos
                );
            }

            Vector4 clusterableObjectCenterClip = Vector4.Transform(
                new Vector4(viewClusterableObjectSphere.Center, 1),
                clipFromViewBevy
            );
            Vector3 objectCenterNdc = ToVector3(clusterableObjectCenterClip) / clusterableObjectCenterClip.W;
            UInt3 clusterCoordinates = NdcPositionToCluster(
                dimensions,
                clusterFactors,
                objectCenterNdc,
                viewClusterableObjectSphere.Center.Z
            );
            uint? zCenter = objectCenterNdc.Z <= 1 ? clusterCoordinates.Z : null;
            uint? yCenter =
                objectCenterNdc.Y > 1 ? null
                : objectCenterNdc.Y < -1 ? dimensions.Y + 1
                : clusterCoordinates.Y;
            _lightBounds[_lightBoundCount++] = new LightBounds(
                light,
                viewClusterableObjectSphere,
                minCluster,
                maxCluster,
                zCenter,
                yCenter,
                spotLightDirSinCos,
                clusterableObject.IsRect
            );
        }

        _lastFrameFarthestZ = farthestZ;

        // The z slices on the workers: each writes only its own clusters, and takes the lights in their order.
        _farZ = farZ;
        _screenSize = screenSize;
        _viewFromClip = viewFromClip;
        _assignSlice ??= AssignSlice;
        Parallel.For(0, (int)dimensions.Z, _assignSlice);
        IndexCount = 0;
        for (int z = 0; z < dimensions.Z; z++)
        {
            IndexCount += _slicePairCounts[z];
        }
    }

    /// <summary>
    /// Writes the offset and the counts of each cluster, two <c>uint4</c> each, and the light indices of all of them,
    /// as Bevy's <c>prepare_clusters</c> does.
    /// </summary>
    public void Write(Span<UInt4> offsetsAndCounts, Span<uint> indices)
    {
        // Most clusters have no light, and a cluster with no light reads no index: one clear writes them all, and only
        // the clusters of the pairs get an offset, at their first pair. A cluster's run of indices can be anywhere, as
        // the shader reads its offset.
        offsetsAndCounts[..(ClusterCount * 2)].Clear();
        _nextIndex.AsSpan(0, ClusterCount).Fill(-1);
        int offset = 0;

        // The pairs are in the order added, and a cluster is in one slice only, so each cluster's lights keep their
        // order.
        for (int z = 0; z < Dimensions.Z; z++)
        {
            ReadOnlySpan<(int Cluster, int Light)> pairs = _slicePairs[z].AsSpan(0, _slicePairCounts[z]);
            foreach ((int cluster, int light) in pairs)
            {
                if (_nextIndex[cluster] < 0)
                {
                    (uint points, uint spots, uint rects) = _counts[cluster];
                    offsetsAndCounts[cluster * 2] = new UInt4((uint)offset, points, spots, rects);
                    _nextIndex[cluster] = offset;
                    offset += (int)(points + spots + rects);
                }

                indices[_nextIndex[cluster]++] = (uint)light;
            }
        }
    }

    // Bevy's ClusterConfig::dimensions_for_screen_size for FixedZ.
    private static UInt3 DimensionsForScreenSize(Vector2 screenSize)
    {
        float aspectRatio = screenSize.X / screenSize.Y;
        float perLayer = TotalClusters / (float)ZSlices;
        float yf = MathF.Sqrt(perLayer / aspectRatio);
        uint x = (uint)(yf * aspectRatio);
        uint y = (uint)yf;

        // check extremes
        if (x == 0)
        {
            x = 1;
            y = (uint)perLayer;
        }

        if (y == 0)
        {
            x = (uint)perLayer;
            y = 1;
        }

        return new UInt3(x, y, ZSlices);
    }

    private static Vector2 CalculateClusterFactors(float near, float far, float zSlices)
    {
        float zSlicesOfLnZFarOverZNear = (zSlices - 1) / MathF.Log(far / near);

        return new Vector2(zSlicesOfLnZFarOverZNear, MathF.Log(near) * zSlicesOfLnZFarOverZNear);
    }

    private static Aabb ComputeAabbForCluster(
        float zNear,
        float zFar,
        Vector2 tileSize,
        Vector2 screenSize,
        Matrix4x4 viewFromClip,
        UInt3 clusterDimensions,
        UInt3 ijk
    )
    {
        Vector3 ijkf = new(ijk.X, ijk.Y, ijk.Z);

        // Calculate the minimum and maximum points in screen space
        Vector2 pMin = new Vector2(ijkf.X, ijkf.Y) * tileSize;
        Vector2 pMax = pMin + tileSize;

        // Convert to view space at the near plane
        // NOTE: 1.0 is the near plane due to using reverse z projections
        Vector4 pMin4 = ScreenToView(screenSize, viewFromClip, pMin, 1);
        Vector4 pMax4 = ScreenToView(screenSize, viewFromClip, pMax, 1);

        float zFarOverZNear = -zFar / -zNear;
        float clusterNear =
            ijkf.Z == 0 ? 0 : -zNear * MathF.Pow(zFarOverZNear, (ijkf.Z - 1) / (clusterDimensions.Z - 1));

        // NOTE: This could be simplified to:
        // cluster_far = cluster_near * z_far_over_z_near;
        float clusterFar =
            clusterDimensions.Z == 1 ? -zFar : -zNear * MathF.Pow(zFarOverZNear, ijkf.Z / (clusterDimensions.Z - 1));

        // Calculate the four intersection points of the min and max points with the cluster near and far planes
        Vector3 pMinNear = LineIntersectionToZPlane(Vector3.Zero, ToVector3(pMin4), clusterNear);
        Vector3 pMinFar = LineIntersectionToZPlane(Vector3.Zero, ToVector3(pMin4), clusterFar);
        Vector3 pMaxNear = LineIntersectionToZPlane(Vector3.Zero, ToVector3(pMax4), clusterNear);
        Vector3 pMaxFar = LineIntersectionToZPlane(Vector3.Zero, ToVector3(pMax4), clusterFar);

        Vector3 clusterMin = Vector3.Min(Vector3.Min(pMinNear, pMinFar), Vector3.Min(pMaxNear, pMaxFar));
        Vector3 clusterMax = Vector3.Max(Vector3.Max(pMinNear, pMinFar), Vector3.Max(pMaxNear, pMaxFar));

        return new Aabb((clusterMin + clusterMax) * 0.5f, (clusterMax - clusterMin) * 0.5f);
    }

    private static float ZSliceToViewZ(float near, float far, uint zSlices, uint zSlice) =>
        zSlice == 0 ? 0 : -near * MathF.Pow(far / near, (zSlice - 1) / (float)(zSlices - 1));

    private static UInt3 NdcPositionToCluster(
        UInt3 clusterDimensions,
        Vector2 clusterFactors,
        Vector3 ndcP,
        float viewZ
    )
    {
        Vector2 fragCoord = Vector2.Clamp(
            (new Vector2(ndcP.X, ndcP.Y) * _halfNegativeY) + _half,
            Vector2.Zero,
            Vector2.One
        );
        Vector2 xy = new(
            MathF.Floor(fragCoord.X * clusterDimensions.X),
            MathF.Floor(fragCoord.Y * clusterDimensions.Y)
        );
        uint zSlice = ViewZToZSlice(clusterFactors, clusterDimensions.Z, viewZ);

        // Rust's `as u32` gives 0 for a NaN, which a light at the camera's own position gives. A C# cast does not.
        uint x = float.IsNaN(xy.X) ? 0 : (uint)xy.X;
        uint y = float.IsNaN(xy.Y) ? 0 : (uint)xy.Y;

        return UInt3.Min(new UInt3(x, y, zSlice), clusterDimensions - new UInt3(1, 1, 1));
    }

    /// <summary>
    /// Calculate bounds for the clusterable object using a view space aabb.
    /// </summary>
    /// <returns>A `(Vec3, Vec3)` containing minimum and maximum with `X` and `Y` in normalized device coordinates with
    /// range `[-1, 1]` and `Z` in view space, with range `[-inf, -f32::MIN_POSITIVE]`.</returns>
    private static (Vector3 Min, Vector3 Max) ClusterSpaceClusterableObjectAabb(
        Matrix4x4 viewFromWorld,
        Matrix4x4 clipFromView,
        Sphere clusterableObjectSphere
    )
    {
        Aabb clusterableObjectAabbView = new(
            Vector3.Transform(clusterableObjectSphere.Center, viewFromWorld),
            new Vector3(clusterableObjectSphere.Radius)
        );
        Vector3 aabbViewMin = clusterableObjectAabbView.Min;
        Vector3 aabbViewMax = clusterableObjectAabbView.Max;

        // Constrain view z to be negative - i.e. in front of the camera
        // When view z is >= 0 (i.e. behind the camera) and perspective projection is in use, the
        // ndc coordinates are flipped. This approach means that all view z values are clamped to
        // be at least -f32::MIN_POSITIVE.
        aabbViewMin.Z = MathF.Min(aabbViewMin.Z, -float.Epsilon);
        aabbViewMax.Z = MathF.Min(aabbViewMax.Z, -float.Epsilon);

        // Is there a cheaper way to do this? The problem is that because of perspective
        // the point at max z but min xy may be less xy in screenspace, and similar. As
        // such, projecting the min and max xy at both the closer and further z and taking
        // the min and max of those projected points addresses this.
        Vector3 xyMinNear = aabbViewMin;
        Vector3 xyMinFar = new(aabbViewMin.X, aabbViewMin.Y, aabbViewMax.Z);
        Vector3 xyMaxNear = new(aabbViewMax.X, aabbViewMax.Y, aabbViewMin.Z);
        Vector3 xyMaxFar = aabbViewMax;
        Vector3 ndcXyMinNear = ToNdc(xyMinNear, clipFromView);
        Vector3 ndcXyMinFar = ToNdc(xyMinFar, clipFromView);
        Vector3 ndcXyMaxNear = ToNdc(xyMaxNear, clipFromView);
        Vector3 ndcXyMaxFar = ToNdc(xyMaxFar, clipFromView);
        Vector3 ndcMin = Vector3.Min(Vector3.Min(ndcXyMinNear, ndcXyMinFar), Vector3.Min(ndcXyMaxNear, ndcXyMaxFar));
        Vector3 ndcMax = Vector3.Max(Vector3.Max(ndcXyMinNear, ndcXyMinFar), Vector3.Max(ndcXyMaxNear, ndcXyMaxFar));

        // clamp to ndc coords without depth
        Vector2 aabbMinNdc = Vector2.Clamp(new Vector2(ndcMin.X, ndcMin.Y), -Vector2.One, Vector2.One);
        Vector2 aabbMaxNdc = Vector2.Clamp(new Vector2(ndcMax.X, ndcMax.Y), -Vector2.One, Vector2.One);

        // pack unadjusted z depth into the vecs
        return (new Vector3(aabbMinNdc, aabbViewMin.Z), new Vector3(aabbMaxNdc, aabbViewMax.Z));
    }

    private static Vector3 ToNdc(Vector3 view, Matrix4x4 clipFromView)
    {
        Vector4 clip = Vector4.Transform(new Vector4(view, 1), clipFromView);

        return ToVector3(clip) / clip.W;
    }

    private static Vector3 LineIntersectionToZPlane(Vector3 origin, Vector3 p, float z)
    {
        Vector3 v = p - origin;
        float t = (z - Vector3.Dot(Vector3.UnitZ, origin)) / Vector3.Dot(Vector3.UnitZ, v);

        return origin + (t * v);
    }

    private static uint ViewZToZSlice(Vector2 clusterFactors, uint zSlices, float viewZ)
    {
        // NOTE: had to use -view_z to make it positive else log(negative) is nan
        float zSlice = (MathF.Log(-viewZ) * clusterFactors.X) - clusterFactors.Y + 1;

        // NOTE: We use min as we may limit the far z plane used for clustering to be closer than
        // the furthest thing being drawn. This means that we need to limit to the maximum cluster.
        // Rust's `as u32` saturates, and NaN is 0: the clamp before the cast does the same.
        return float.IsNaN(zSlice) ? 0 : (uint)Math.Clamp(zSlice, 0, zSlices - 1);
    }

    private static Vector4 ClipToView(Matrix4x4 viewFromClip, Vector4 clip)
    {
        Vector4 view = Vector4.Transform(clip, viewFromClip);

        return view / view.W;
    }

    private static Vector4 ScreenToView(Vector2 screenSize, Matrix4x4 viewFromClip, Vector2 screen, float ndcZ)
    {
        Vector2 texCoord = screen / screenSize;
        Vector4 clip = new((texCoord.X * 2) - 1, ((1 - texCoord.Y) * 2) - 1, ndcZ, 1);

        return ClipToView(viewFromClip, clip);
    }

    // NOTE: This exploits the fact that a x-plane normal has only x and z components
    private static float GetDistanceX(HalfSpace plane, Vector3 point) =>
        (plane.NormalD.X * point.X) + (plane.NormalD.Z * point.Z);

    // NOTE: This exploits the fact that a z-plane normal has only a z component. Bevy returns None where this returns
    // false and leaves the sphere as it was.
    private static bool ProjectToPlaneZ(ref Sphere zObject, HalfSpace zPlane)
    {
        // p = sphere center
        // n = plane normal
        // d = n.p if p is in the plane
        // NOTE: For a z-plane, n.p is equivalent to n.z * p.z
        float z = zPlane.NormalD.W / zPlane.NormalD.Z;
        float distanceToPlane = z - zObject.Center.Z;
        if (MathF.Abs(distanceToPlane) > zObject.Radius)
            return false;

        zObject = new Sphere(
            new Vector3(zObject.Center.X, zObject.Center.Y, z),
            MathF.Sqrt((zObject.Radius * zObject.Radius) - (distanceToPlane * distanceToPlane))
        );

        return true;
    }

    // NOTE: This exploits the fact that a y-plane normal has only y and z components. Bevy returns None where this
    // returns false and leaves the sphere as it was.
    private static bool ProjectToPlaneY(ref Sphere yObject, HalfSpace yPlane)
    {
        float distanceToPlane = -((yObject.Center.Y * yPlane.NormalD.Y) + (yObject.Center.Z * yPlane.NormalD.Z));
        if (MathF.Abs(distanceToPlane) > yObject.Radius)
            return false;

        Vector3 normal = new(yPlane.NormalD.X, yPlane.NormalD.Y, yPlane.NormalD.Z);
        yObject = new Sphere(
            yObject.Center + (distanceToPlane * normal),
            MathF.Sqrt((yObject.Radius * yObject.Radius) - (distanceToPlane * distanceToPlane))
        );

        return true;
    }

    // Bevy's Frustum::intersects_sphere with the far plane: out when the sphere is wholly behind one plane.
    private static bool IntersectsSphere(ReadOnlySpan<Vector4> frustum, Sphere sphere)
    {
        foreach (Vector4 plane in frustum)
        {
            if (Vector3.Dot(new Vector3(plane.X, plane.Y, plane.Z), sphere.Center) + plane.W + sphere.Radius <= 0)
                return false;
        }

        return true;
    }

    private static Vector3 ToVector3(Vector4 v) => new(v.X, v.Y, v.Z);

    private static Sphere ToSphere(Aabb aabb) => new(aabb.Center, aabb.HalfExtents.Length());

    private static void EnsureLength<T>(ref T[] array, int length)
    {
        if (array.Length < length)
            array = new T[length];
    }

    // Bevy's ObjectsInClusterCpu::add_*_light, into the pairs of a slice, without the count of the kind, which the
    // caller adds. The lights come in the order of the kinds, so a cluster's list does too.
    private static void Add(ref (int Cluster, int Light)[] pairs, ref int count, int cluster, int light)
    {
        if (count == pairs.Length)
            Array.Resize(ref pairs, Math.Max(256, pairs.Length * 2));

        pairs[count++] = (cluster, light);
    }

    // The z loop of Bevy's light loop for slice zIndex: the clusters of the slice, which no other slice writes.
    private void AssignSlice(int zIndex)
    {
        uint z = (uint)zIndex;
        UInt3 dimensions = Dimensions;
        float farZ = _farZ;
        Vector2 screenSize = _screenSize;
        Matrix4x4 viewFromClip = _viewFromClip;
        (int Cluster, int Light)[] pairs = _slicePairs[zIndex];
        int pairCount = 0;
        for (int i = 0; i < _lightBoundCount; i++)
        {
            (
                int light,
                Sphere viewClusterableObjectSphere,
                UInt3 minCluster,
                UInt3 maxCluster,
                uint? zCenter,
                uint? yCenter,
                (Vector3 Direction, float Sin, float Cos)? spotLightDirSinCos,
                bool isRect
            ) = _lightBounds[i];
            if (z < minCluster.Z || z > maxCluster.Z)
                continue;

            float range = viewClusterableObjectSphere.Radius;
            Sphere zObject = viewClusterableObjectSphere;
            if (zCenter is not { } zc || z != zc)
            {
                // The z plane closer to the clusterable object has the
                // larger radius circle where the light sphere
                // intersects the z plane.
                HalfSpace zPlane = zCenter is { } zcLess && z < zcLess ? _zPlanes[z + 1] : _zPlanes[z];

                // Project the sphere to this z plane and use its radius as the radius of a
                // new, refined sphere.
                if (!ProjectToPlaneZ(ref zObject, zPlane))
                    continue;
            }

            for (uint y = minCluster.Y; y <= maxCluster.Y; y++)
            {
                Sphere yObject = zObject;
                if (yCenter is not { } yc || y != yc)
                {
                    // The y plane closer to the clusterable object has
                    // the larger radius circle where the light sphere
                    // intersects the y plane.
                    HalfSpace yPlane = yCenter is { } ycLess && y < ycLess ? _yPlanes[y + 1] : _yPlanes[y];

                    // Project the refined sphere to this y plane and use its radius as the
                    // radius of a new, even more refined sphere.
                    if (!ProjectToPlaneY(ref yObject, yPlane))
                        continue;
                }

                // Loop from the left to find the first affected cluster
                uint minX = minCluster.X;
                while (minX < maxCluster.X && -GetDistanceX(_xPlanes[minX + 1], yObject.Center) + yObject.Radius <= 0)
                {
                    minX++;
                }

                // Loop from the right to find the last affected cluster
                uint maxX = maxCluster.X;
                while (maxX > minX && GetDistanceX(_xPlanes[(int)maxX], yObject.Center) + yObject.Radius <= 0)
                {
                    maxX--;
                }

                int clusterIndex = (int)((((y * dimensions.X) + minX) * dimensions.Z) + z);
                if (spotLightDirSinCos is { } spot)
                {
                    for (uint x = minX; x <= maxX; x++)
                    {
                        // further culling for spot lights
                        // get or initialize cluster bounding sphere
                        if (!_hasClusterAabbSphere[clusterIndex])
                        {
                            _clusterAabbSpheres[clusterIndex] = ToSphere(
                                ComputeAabbForCluster(
                                    FirstSliceDepth,
                                    farZ,
                                    _tileSize,
                                    screenSize,
                                    viewFromClip,
                                    dimensions,
                                    new UInt3(x, y, z)
                                )
                            );
                            _hasClusterAabbSphere[clusterIndex] = true;
                        }

                        Sphere clusterAabbSphere = _clusterAabbSpheres[clusterIndex];

                        // test -- based on https://bartwronski.com/2017/04/13/cull-that-cone/
                        Vector3 spotLightOffset = viewClusterableObjectSphere.Center - clusterAabbSphere.Center;
                        float spotLightDistSq = spotLightOffset.LengthSquared();
                        float v1Len = Vector3.Dot(spotLightOffset, spot.Direction);
                        float distanceClosestPoint =
                            (spot.Cos * MathF.Sqrt(spotLightDistSq - (v1Len * v1Len))) - (v1Len * spot.Sin);
                        bool angleCull = distanceClosestPoint > clusterAabbSphere.Radius;
                        bool frontCull = v1Len > clusterAabbSphere.Radius + range;
                        bool backCull = v1Len < -clusterAabbSphere.Radius;
                        if (!angleCull && !frontCull && !backCull)
                        {
                            // this cluster is affected by the spot light
                            Add(ref pairs, ref pairCount, clusterIndex, light);
                            _counts[clusterIndex].Spots++;
                        }

                        clusterIndex += (int)dimensions.Z;
                    }
                }
                else if (isRect)
                {
                    // This might be worth refining to cull clusters behind the light
                    for (uint x = minX; x <= maxX; x++)
                    {
                        Add(ref pairs, ref pairCount, clusterIndex, light);
                        _counts[clusterIndex].Rects++;
                        clusterIndex += (int)dimensions.Z;
                    }
                }
                else
                {
                    for (uint x = minX; x <= maxX; x++)
                    {
                        // all clusters within range are affected by point lights
                        Add(ref pairs, ref pairCount, clusterIndex, light);
                        _counts[clusterIndex].Points++;
                        clusterIndex += (int)dimensions.Z;
                    }
                }
            }
        }

        _slicePairs[zIndex] = pairs;
        _slicePairCounts[zIndex] = pairCount;
    }

    // Bevy's Clusters::update.
    private void Update(Vector2 screenSize, UInt3 requestedDimensions)
    {
        Vector2 tileSize = Vector2.Max(
            new Vector2(
                MathF.Ceiling(screenSize.X / requestedDimensions.X),
                MathF.Ceiling(screenSize.Y / requestedDimensions.Y)
            ),
            Vector2.One
        );
        _tileSize = tileSize;
        Dimensions = new UInt3(
            Math.Max((uint)MathF.Ceiling(screenSize.X / tileSize.X), 1),
            Math.Max((uint)MathF.Ceiling(screenSize.Y / tileSize.Y), 1),
            Math.Max(requestedDimensions.Z, 1)
        );
    }

    // Bevy's Clusters::reset_for_new_frame, with the arrays kept to be filled again, and the cluster bounding spheres
    // of Bevy's assign_objects_to_clusters made empty.
    private void ResetForNewFrame(int clusterCount, int lightCount)
    {
        EnsureLength(ref _lightBounds, lightCount);
        _lightBoundCount = 0;
        if (_slicePairs.Length < Dimensions.Z)
        {
            Array.Resize(ref _slicePairs, (int)Dimensions.Z);
            Array.Resize(ref _slicePairCounts, (int)Dimensions.Z);
            for (int z = 0; z < _slicePairs.Length; z++)
            {
                _slicePairs[z] ??= [];
            }
        }

        EnsureLength(ref _counts, clusterCount);
        EnsureLength(ref _nextIndex, clusterCount);
        EnsureLength(ref _clusterAabbSpheres, clusterCount);
        EnsureLength(ref _hasClusterAabbSphere, clusterCount);
        Array.Clear(_counts, 0, clusterCount);
        Array.Clear(_hasClusterAabbSphere, 0, clusterCount);
    }

    /// <summary>
    /// Bevy's HalfSpace: a plane as its normal and its distance, which is <c>normal_d</c>.
    /// </summary>
    private readonly record struct HalfSpace(Vector4 NormalD);

    private readonly record struct Sphere(Vector3 Center, float Radius);

    // A light in the view's frustum: its index, its sphere in view space, the clusters of its bounds, the slice and the
    // row of its center (none when it is out of the view), and the direction and the angle of a spot light.
    private readonly record struct LightBounds(
        int Light,
        Sphere ViewSphere,
        UInt3 MinCluster,
        UInt3 MaxCluster,
        uint? ZCenter,
        uint? YCenter,
        (Vector3 Direction, float Sin, float Cos)? Spot,
        bool IsRect
    );

    private readonly record struct Aabb(Vector3 Center, Vector3 HalfExtents)
    {
        public Vector3 Min => Center - HalfExtents;

        public Vector3 Max => Center + HalfExtents;
    }
}
