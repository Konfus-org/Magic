using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.ForwardRendering;

/// <summary>
/// The clusters of a view and the lights in each: a port of the CPU path of Bevy's
/// <c>crates/bevy_light/src/cluster/assign.rs</c> (<c>assign_objects_to_clusters</c> and its helpers) and of
/// <c>Clusters</c> and <c>ClusterConfig</c> in <c>crates/bevy_light/src/cluster/mod.rs</c>, Bevy v0.20.1, MIT or
/// Apache-2.0 (THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// <para>
/// Changes from the source: the views are perspective; the lights are the scene's point and spot lights, with no render
/// layers; the cluster config is Bevy's default (<c>FixedZ</c> of 4096 clusters in 24 slices, the first 5 m deep, the
/// far z the farthest light's), with storage buffers, so it never resizes; and the lists are written straight into the
/// arrays that the GPU reads.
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

    private readonly List<HalfSpace> _xPlanes = [];

    private readonly List<HalfSpace> _yPlanes = [];

    private readonly List<HalfSpace> _zPlanes = [];

    private readonly List<Sphere?> _clusterAabbSpheres = [];

    /// <summary>
    /// The lights of each cluster, point lights first: an index list for each cluster.
    /// </summary>
    private readonly List<List<int>> _objects = [];

    private readonly List<(uint Points, uint Spots)> _counts = [];

    private float? _lastFrameFarthestZ;

    public UInt3 Dimensions { get; private set; }

    public Vector2 TileSize { get; private set; }

    public float Near { get; private set; }

    public float Far { get; private set; }

    /// <summary>
    /// The cluster factors that the shader reads: xy the clusters per pixel, zw Bevy's <c>calculate_cluster_factors</c>.
    /// </summary>
    public Vector4 Factors { get; private set; }

    public int ClusterCount => (int)(Dimensions.X * Dimensions.Y * Dimensions.Z);

    /// <summary>
    /// How many light indices the clusters hold.
    /// </summary>
    public int IndexCount
    {
        get
        {
            int count = 0;
            for (int cluster = 0; cluster < ClusterCount; cluster++)
            {
                count += _objects[cluster].Count;
            }

            return count;
        }
    }

    /// <summary>
    /// Assigns each light of <paramref name="lights"/> to the clusters of the view that it reaches.
    /// </summary>
    /// <param name="viewFromWorld">Magic's view from the world, which looks along +Z.</param>
    /// <param name="clipFromView">Magic's projection, reversed and infinite, without the jitter.</param>
    /// <param name="screenSize">The pixels of the view.</param>
    /// <param name="frustum">The planes of the view's frustum in the world, facing in.</param>
    /// <param name="lights">The point lights, then the spot lights.</param>
    public void Assign(
        Matrix4x4 viewFromWorld,
        Matrix4x4 clipFromView,
        Vector2 screenSize,
        ReadOnlySpan<Vector4> frustum,
        ReadOnlySpan<SceneLight> lights
    )
    {
        // Bevy's matrices: its view space looks along -Z.
        Matrix4x4 viewFromWorldBevy = viewFromWorld * _flipZ;
        Matrix4x4 clipFromViewBevy = _flipZ * clipFromView;
        Matrix4x4.Invert(clipFromViewBevy, out Matrix4x4 viewFromClip);
        float viewFromWorldScaleMax = 1;
        Vector3 viewFromWorldScale = Vector3.One;

        UInt3 requested = DimensionsForScreenSize(screenSize);
        float farZ = _lastFrameFarthestZ ?? DefaultFarDepth;
        float firstSliceDepth = FirstSliceDepth;
        // NOTE: Ensure the far_z is at least as far as the first_depth_slice to avoid clustering problems.
        farZ = MathF.Max(farZ, firstSliceDepth);
        Vector2 clusterFactors = CalculateClusterFactors(firstSliceDepth, farZ, requested.Z);
        Update(screenSize, requested);
        Near = firstSliceDepth;
        Far = farZ;
        Factors = new Vector4(
            Dimensions.X / screenSize.X,
            Dimensions.Y / screenSize.Y,
            clusterFactors.X,
            clusterFactors.Y
        );

        int clusterCount = ClusterCount;
        ResetForNewFrame(clusterCount);
        float farthestZ = 0;
        Vector4 viewFromWorldRow2 = new(
            viewFromWorldBevy.M13,
            viewFromWorldBevy.M23,
            viewFromWorldBevy.M33,
            viewFromWorldBevy.M43
        );

        // initialize empty cluster bounding spheres
        _clusterAabbSpheres.Clear();
        for (int i = 0; i < clusterCount; i++)
        {
            _clusterAabbSpheres.Add(null);
        }

        // Calculate the x/y/z cluster frustum planes in view space
        _xPlanes.Clear();
        _yPlanes.Clear();
        _zPlanes.Clear();
        float xSlices = Dimensions.X;
        for (uint x = 0; x <= Dimensions.X; x++)
        {
            float xProportion = x / xSlices;
            float xPos = (xProportion * 2) - 1;
            Vector3 nb = ToVector3(ClipToView(viewFromClip, new Vector4(xPos, -1, 1, 1)));
            Vector3 nt = ToVector3(ClipToView(viewFromClip, new Vector4(xPos, 1, 1, 1)));
            Vector3 normal = Vector3.Cross(nb, nt);
            float d = Vector3.Dot(nb, normal);
            _xPlanes.Add(new HalfSpace(new Vector4(normal, d)));
        }

        float ySlices = Dimensions.Y;
        for (uint y = 0; y <= Dimensions.Y; y++)
        {
            float yProportion = 1 - (y / ySlices);
            float yPos = (yProportion * 2) - 1;
            Vector3 nl = ToVector3(ClipToView(viewFromClip, new Vector4(-1, yPos, 1, 1)));
            Vector3 nr = ToVector3(ClipToView(viewFromClip, new Vector4(1, yPos, 1, 1)));
            Vector3 normal = Vector3.Cross(nr, nl);
            float d = Vector3.Dot(nr, normal);
            _yPlanes.Add(new HalfSpace(new Vector4(normal, d)));
        }

        uint zSlices = Dimensions.Z;
        for (uint z = 0; z <= zSlices; z++)
        {
            float viewZ = ZSliceToViewZ(firstSliceDepth, farZ, zSlices, z);
            Vector3 normal = -Vector3.UnitZ;
            float d = viewZ * normal.Z;
            _zPlanes.Add(new HalfSpace(new Vector4(normal, d)));
        }

        for (int light = 0; light < lights.Length; light++)
        {
            SceneLight clusterableObject = lights[light];
            Sphere clusterableObjectSphere = new(clusterableObject.Position, clusterableObject.Range);

            // Check if the clusterable object is within the view frustum
            if (!IntersectsSphere(frustum, clusterableObjectSphere))
                continue;

            Vector3 centerView = Transform(clusterableObjectSphere.Center, viewFromWorldBevy);

            // note: caching seems to be slower than calling twice for this aabb calculation
            (Vector3 aabbMin, Vector3 aabbMax) = ClusterSpaceClusterableObjectAabb(
                viewFromWorldBevy,
                viewFromWorldScale,
                clipFromViewBevy,
                clusterableObjectSphere
            );
            UInt3 minCluster = NdcPositionToCluster(Dimensions, clusterFactors, aabbMin, aabbMin.Z);
            UInt3 maxCluster = NdcPositionToCluster(Dimensions, clusterFactors, aabbMax, aabbMax.Z);
            (minCluster, maxCluster) = (UInt3.Min(minCluster, maxCluster), UInt3.Max(minCluster, maxCluster));

            // What follows is the Iterative Sphere Refinement algorithm from Just Cause 3
            // Persson et al, Practical Clustered Shading
            // http://newq.net/dl/pub/s2015_practical.pdf
            // NOTE: A sphere under perspective projection is no longer a sphere. It gets
            // stretched and warped, which prevents simpler algorithms from being correct
            // as they often assume that the widest part of the sphere under projection is the
            // center point on the axis of interest plus the radius, and that is not true!
            Sphere viewClusterableObjectSphere = new(
                centerView,
                clusterableObjectSphere.Radius * viewFromWorldScaleMax
            );
            float thisObjectFarZ =
                -Vector4.Dot(viewFromWorldRow2, new Vector4(clusterableObject.Position, 1))
                + (clusterableObject.Range * viewFromWorldScale.Z);
            farthestZ = MathF.Max(farthestZ, thisObjectFarZ);

            (Vector3 Direction, float Sin, float Cos)? spotLightDirSinCos = null;
            if (clusterableObject.IsSpot)
            {
                (float angleSin, float angleCos) = MathF.SinCos(clusterableObject.OuterAngle);
                // Bevy's transform.back() is the opposite of where the spot shines: the spot's direction turned around.
                Vector3 back = -clusterableObject.Direction;
                spotLightDirSinCos = (
                    Vector3.Normalize(TransformDirection(back, viewFromWorldBevy)),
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
                Dimensions,
                clusterFactors,
                objectCenterNdc,
                viewClusterableObjectSphere.Center.Z
            );
            uint? zCenter = objectCenterNdc.Z <= 1 ? clusterCoordinates.Z : null;
            uint? yCenter =
                objectCenterNdc.Y > 1 ? null
                : objectCenterNdc.Y < -1 ? Dimensions.Y + 1
                : clusterCoordinates.Y;
            for (uint z = minCluster.Z; z <= maxCluster.Z; z++)
            {
                Sphere zObject = viewClusterableObjectSphere;
                if (zCenter is not { } zc || z != zc)
                {
                    // The z plane closer to the clusterable object has the
                    // larger radius circle where the light sphere
                    // intersects the z plane.
                    HalfSpace zPlane = zCenter is { } zcLess && z < zcLess ? _zPlanes[(int)z + 1] : _zPlanes[(int)z];

                    // Project the sphere to this z plane and use its radius as the radius of a
                    // new, refined sphere.
                    if (ProjectToPlaneZ(zObject, zPlane) is { } projected)
                        zObject = projected;
                    else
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
                        HalfSpace yPlane =
                            yCenter is { } ycLess && y < ycLess ? _yPlanes[(int)y + 1] : _yPlanes[(int)y];

                        // Project the refined sphere to this y plane and use its radius as the
                        // radius of a new, even more refined sphere.
                        if (ProjectToPlaneY(yObject, yPlane) is { } projected)
                            yObject = projected;
                        else
                            continue;
                    }

                    // Loop from the left to find the first affected cluster
                    uint minX = minCluster.X;
                    while (
                        minX < maxCluster.X
                        && -GetDistanceX(_xPlanes[(int)minX + 1], yObject.Center) + yObject.Radius <= 0
                    )
                    {
                        minX++;
                    }

                    // Loop from the right to find the last affected cluster
                    uint maxX = maxCluster.X;
                    while (maxX > minX && GetDistanceX(_xPlanes[(int)maxX], yObject.Center) + yObject.Radius <= 0)
                    {
                        maxX--;
                    }

                    int clusterIndex = (int)((((y * Dimensions.X) + minX) * Dimensions.Z) + z);
                    if (spotLightDirSinCos is { } spot)
                    {
                        for (uint x = minX; x <= maxX; x++)
                        {
                            // further culling for spot lights
                            // get or initialize cluster bounding sphere
                            Sphere clusterAabbSphere = _clusterAabbSpheres[clusterIndex] ??= ToSphere(
                                ComputeAabbForCluster(
                                    firstSliceDepth,
                                    farZ,
                                    TileSize,
                                    screenSize,
                                    viewFromClip,
                                    Dimensions,
                                    new UInt3(x, y, z)
                                )
                            );

                            // test -- based on https://bartwronski.com/2017/04/13/cull-that-cone/
                            Vector3 spotLightOffset = viewClusterableObjectSphere.Center - clusterAabbSphere.Center;
                            float spotLightDistSq = spotLightOffset.LengthSquared();
                            float v1Len = Vector3.Dot(spotLightOffset, spot.Direction);
                            float distanceClosestPoint =
                                (spot.Cos * MathF.Sqrt(spotLightDistSq - (v1Len * v1Len))) - (v1Len * spot.Sin);
                            bool angleCull = distanceClosestPoint > clusterAabbSphere.Radius;
                            bool frontCull =
                                v1Len > clusterAabbSphere.Radius + (clusterableObject.Range * viewFromWorldScaleMax);
                            bool backCull = v1Len < -clusterAabbSphere.Radius;
                            if (!angleCull && !frontCull && !backCull)
                            {
                                // this cluster is affected by the spot light
                                AddSpotLight(clusterIndex, light);
                            }

                            clusterIndex += (int)Dimensions.Z;
                        }
                    }
                    else
                    {
                        for (uint x = minX; x <= maxX; x++)
                        {
                            // all clusters within range are affected by point lights
                            AddPointLight(clusterIndex, light);
                            clusterIndex += (int)Dimensions.Z;
                        }
                    }
                }
            }
        }

        _lastFrameFarthestZ = farthestZ;
    }

    /// <summary>
    /// Writes the offset and the counts of each cluster, two <c>uint4</c> each, and the light indices of all of them,
    /// as Bevy's <c>prepare_clusters</c> does.
    /// </summary>
    /// <returns>How many indices it wrote.</returns>
    public int Write(Span<UInt4> offsetsAndCounts, Span<uint> indices)
    {
        int written = 0;
        for (int cluster = 0; cluster < ClusterCount; cluster++)
        {
            List<int> objects = _objects[cluster];
            (uint points, uint spots) = _counts[cluster];
            offsetsAndCounts[cluster * 2] = new UInt4((uint)written, points, spots, 0);
            offsetsAndCounts[(cluster * 2) + 1] = default;
            foreach (int index in CollectionsMarshal.AsSpan(objects))
            {
                indices[written++] = (uint)index;
            }
        }

        return written;
    }

    // Bevy's ClusterConfig::dimensions_for_screen_size for FixedZ.
    private static UInt3 DimensionsForScreenSize(Vector2 screenSize)
    {
        float aspectRatio = screenSize.X / screenSize.Y;
        uint zSlices = ZSlices;
        float perLayer = TotalClusters / (float)zSlices;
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

        return new UInt3(x, y, zSlices);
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

        return UInt3.Min(new UInt3((uint)xy.X, (uint)xy.Y, zSlice), clusterDimensions - new UInt3(1, 1, 1));
    }

    /// <summary>
    /// Calculate bounds for the clusterable object using a view space aabb.
    /// </summary>
    /// <returns>A `(Vec3, Vec3)` containing minimum and maximum with `X` and `Y` in normalized device coordinates with
    /// range `[-1, 1]` and `Z` in view space, with range `[-inf, -f32::MIN_POSITIVE]`.</returns>
    private static (Vector3 Min, Vector3 Max) ClusterSpaceClusterableObjectAabb(
        Matrix4x4 viewFromWorld,
        Vector3 viewFromWorldScale,
        Matrix4x4 clipFromView,
        Sphere clusterableObjectSphere
    )
    {
        Aabb clusterableObjectAabbView = new(
            Transform(clusterableObjectSphere.Center, viewFromWorld),
            clusterableObjectSphere.Radius * Vector3.Abs(viewFromWorldScale)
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

    // NOTE: This exploits the fact that a z-plane normal has only a z component
    private static Sphere? ProjectToPlaneZ(Sphere zObject, HalfSpace zPlane)
    {
        // p = sphere center
        // n = plane normal
        // d = n.p if p is in the plane
        // NOTE: For a z-plane, n.p is equivalent to n.z * p.z
        float z = zPlane.NormalD.W / zPlane.NormalD.Z;
        float distanceToPlane = z - zObject.Center.Z;
        if (MathF.Abs(distanceToPlane) > zObject.Radius)
            return null;

        return new Sphere(
            new Vector3(zObject.Center.X, zObject.Center.Y, z),
            MathF.Sqrt((zObject.Radius * zObject.Radius) - (distanceToPlane * distanceToPlane))
        );
    }

    // NOTE: This exploits the fact that a y-plane normal has only y and z components
    private static Sphere? ProjectToPlaneY(Sphere yObject, HalfSpace yPlane)
    {
        float distanceToPlane = -((yObject.Center.Y * yPlane.NormalD.Y) + (yObject.Center.Z * yPlane.NormalD.Z));
        if (MathF.Abs(distanceToPlane) > yObject.Radius)
            return null;

        Vector3 normal = new(yPlane.NormalD.X, yPlane.NormalD.Y, yPlane.NormalD.Z);

        return new Sphere(
            yObject.Center + (distanceToPlane * normal),
            MathF.Sqrt((yObject.Radius * yObject.Radius) - (distanceToPlane * distanceToPlane))
        );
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

    private static Vector3 Transform(Vector3 point, Matrix4x4 m) => Vector3.Transform(point, m);

    private static Vector3 TransformDirection(Vector3 direction, Matrix4x4 m) => Vector3.TransformNormal(direction, m);

    private static Vector3 ToVector3(Vector4 v) => new(v.X, v.Y, v.Z);

    private static Sphere ToSphere(Aabb aabb) => new(aabb.Center, aabb.HalfExtents.Length());

    // Bevy's ObjectsInClusterCpu::add_point_light. The lights come points first, so a cluster's list is too.
    private void AddPointLight(int cluster, int light)
    {
        _objects[cluster].Add(light);
        (uint points, uint spots) = _counts[cluster];
        _counts[cluster] = (points + 1, spots);
    }

    private void AddSpotLight(int cluster, int light)
    {
        _objects[cluster].Add(light);
        (uint points, uint spots) = _counts[cluster];
        _counts[cluster] = (points, spots + 1);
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
        TileSize = tileSize;
        Dimensions = new UInt3(
            Math.Max((uint)MathF.Ceiling(screenSize.X / tileSize.X), 1),
            Math.Max((uint)MathF.Ceiling(screenSize.Y / tileSize.Y), 1),
            Math.Max(requestedDimensions.Z, 1)
        );
    }

    // Bevy's Clusters::reset_for_new_frame, with the lists kept to be filled again.
    private void ResetForNewFrame(int clusterCount)
    {
        while (_objects.Count < clusterCount)
        {
            _objects.Add([]);
            _counts.Add(default);
        }

        for (int i = 0; i < clusterCount; i++)
        {
            _objects[i].Clear();
            _counts[i] = default;
        }
    }

    /// <summary>
    /// Bevy's HalfSpace: a plane as its normal and its distance, which is <c>normal_d</c>.
    /// </summary>
    private readonly record struct HalfSpace(Vector4 NormalD);

    private readonly record struct Sphere(Vector3 Center, float Radius);

    private readonly record struct Aabb(Vector3 Center, Vector3 HalfExtents)
    {
        public Vector3 Min => Center - HalfExtents;

        public Vector3 Max => Center + HalfExtents;
    }
}

/// <summary>
/// Three unsigned integers, as Bevy's <c>UVec3</c>.
/// </summary>
internal readonly record struct UInt3(uint X, uint Y, uint Z)
{
    public static UInt3 operator -(UInt3 a, UInt3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static UInt3 Min(UInt3 a, UInt3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));

    public static UInt3 Max(UInt3 a, UInt3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
}

/// <summary>
/// Four unsigned integers, as a shader's <c>uint4</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct UInt4(uint X, uint Y, uint Z, uint W);
