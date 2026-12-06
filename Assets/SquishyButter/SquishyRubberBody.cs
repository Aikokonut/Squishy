
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class SquishyRubberBody : MonoBehaviour
{
    [Header("Sprite")]
    [SerializeField] private Sprite sourceSprite;
    [SerializeField] private Color tint = Color.white;
    [SerializeField] private bool useSpritePhysicsShape = true;
    [SerializeField, Range(8, 256)] private int pointCount = 64;

    [Header("Rubber")]
    [SerializeField, Range(1, 12)] private int solverIterations = 6;
    [SerializeField, Min(0f)] private float stiffness = 0.92f;
    [SerializeField, Min(0f)] private float shapeRecovery = 5f;
    [SerializeField, Min(0f)] private float damping = 0.985f;
    [SerializeField, Range(0.5f, 1.5f)] private float volumePreservation = 1f;
    [SerializeField, Min(0f)] private float maxStretch = 2.2f;

    [Header("Touch")]
    [SerializeField, Min(0.01f)] private float grabRadius = 0.55f;
    [SerializeField, Range(0.1f, 1f)] private float grabInfluence = 0.8f;
    [SerializeField, Min(0f)] private float grabSpring = 90f;
    [SerializeField, Min(0f)] private float maxGrabAcceleration = 180f;

    [Header("Press / Indentation")]
    [SerializeField, Min(0f)] private float pressStrength = 1.8f;
    [SerializeField, Min(0f)] private float maxPressDisplacement = 0.045f;
    [SerializeField, Range(1, 12)] private int pressSpread = 5;
    [SerializeField, Range(0f, 1f)] private float sideBulge = 0.22f;



    private Vector2[] positions, previous, rest;
    private Vector3[] meshVertices;
    private Vector2[] meshUvs;
    private int[] triangles;

    private readonly Vector2[] grabTargets = new Vector2[5];
    private readonly Vector2[] grabLocalTargets = new Vector2[5];
    private readonly Vector2[] grabOffsets = new Vector2[5];
    private readonly int[] grabIndices = new int[5];
    private readonly bool[] grabActive = new bool[5];

    private float[] restEdgeLengths, grabWeights;
    private Vector2[] spriteVertices, spriteUvs;
    private ushort[] spriteTriangles;

    private int grabSpread;
    private float grabPointScale, restArea;

    private Mesh mesh;
    private MeshFilter meshFilter;
    private MeshRenderer meshRenderer;
    private Material runtimeMaterial;
    private bool built;

    public bool IsBuilt => built;
    public int PointCount => positions == null ? 0 : positions.Length;
    public Sprite SourceSprite => sourceSprite;

    private SoftBodyPhysics softBodyPhysics;
    private Vector2[] cachedSoftRest;
    private int cachedSoftRestVersion = -1;

    private void Awake()
    {
        Build();
        RefreshDisplayRenderers();
    }

    public Vector2 GetRestPoint(float normalizedIndex)
    {
        if (rest == null || rest.Length == 0)
            return Vector2.zero;

        float index = Mathf.Repeat(normalizedIndex, 1f) * rest.Length;
        int a = Mathf.FloorToInt(index);
        int b = (a + 1) % rest.Length;

        return Vector2.Lerp(rest[a], rest[b], index - a);
    }

    public Vector2 GetRestPointByIndex(int index)
    {
        if (rest == null || rest.Length == 0)
            return Vector2.zero;

        if (index < 0)
            index = (index % rest.Length + rest.Length) % rest.Length;
        else if (index >= rest.Length)
            index %= rest.Length;

        return rest[index];
    }

    private void OnDestroy()
    {
        if (mesh != null) Destroy(mesh);
        if (runtimeMaterial != null) Destroy(runtimeMaterial);
    }

    public void SetSprite(Sprite sprite)
    {
        sourceSprite = sprite;
        if (built) Build();
    }

    public void EnsurePointCount(int count)
    {
        count = Mathf.Clamp(count, 8, 256);
        if (built && pointCount == count && rest != null && rest.Length == count)
            return;

        pointCount = count;
        Build();
    }

    public void RefreshDisplayRenderers()
    {
        ApplyDisplayRenderers(GetComponent<SpriteRenderer>());
    }

    [ContextMenu("Build Rubber Body")]
    public void Build()
    {
        built = false;
        meshFilter = GetComponent<MeshFilter>();
        meshRenderer = GetComponent<MeshRenderer>();
        softBodyPhysics = GetComponent<SoftBodyPhysics>();

        SpriteRenderer sourceRenderer = GetComponent<SpriteRenderer>();

        if (mesh != null) Destroy(mesh);

        mesh = new Mesh { name = "Squishy Rubber Mesh" };
        mesh.MarkDynamic();
        meshFilter.sharedMesh = mesh;

        List<Vector2> outline = BuildOutline();
        int count = Mathf.Clamp(pointCount, 8, 256);

        positions = new Vector2[count];
        previous = new Vector2[count];
        rest = new Vector2[count];

        // Boundary vertices + one centre vertex (last) for a deformation-safe centre fan.
        meshVertices = new Vector3[count + 1];
        meshUvs = new Vector2[count + 1];
        restEdgeLengths = new float[count];

        grabPointScale = count / 64f;
        grabSpread = Mathf.Max(1, Mathf.CeilToInt(5f * grabPointScale));
        grabWeights = new float[grabSpread + 1];

        for (int i = 0; i <= grabSpread; i++)
        {
            float offset = i / grabPointScale;
            grabWeights[i] = Mathf.Exp(-offset * offset * 0.22f) * grabInfluence;
        }

        // Ensure CCW before arc-length parameterization so index 0 stays at top-center.
        if (ComputeArea(outline) < 0f)
            outline.Reverse();

        float perimeter = 0f;
        float[] outlineLengths = new float[outline.Count];

        for (int i = 0; i < outline.Count; i++)
        {
            outlineLengths[i] = Vector2.Distance(
                outline[i], outline[(i + 1) % outline.Count]);

            perimeter += outlineLengths[i];
        }

        float startT = FindTopCenterArcT(outline, outlineLengths, perimeter);

        for (int i = 0; i < count; i++)
        {
            float t = Mathf.Repeat(startT + (float)i / count, 1f);
            Vector2 p = SamplePolygon(outline, outlineLengths, perimeter, t);
            rest[i] = positions[i] = previous[i] = p;
        }

        if (ComputeArea(rest) < 0f)
            ReversePolygonInPlace(rest, positions, previous);

        cachedSoftRestVersion = -1;

        for (int i = 0; i < count; i++)
            restEdgeLengths[i] = Vector2.Distance(rest[i], rest[(i + 1) % count]);

        restArea = Mathf.Abs(ComputeArea(rest));

        // Centre fan follows the deformed outline (concave sides stay correct, both ends identical).
        triangles = new int[count * 3];
        for (int i = 0; i < count; i++)
        {
            triangles[i * 3] = count;
            triangles[i * 3 + 1] = i;
            triangles[i * 3 + 2] = (i + 1) % count;
        }

        BuildUvs();

        mesh.vertices = meshVertices;
        mesh.uv = meshUvs;
        mesh.triangles = triangles;

        ApplySpriteMaterial();
        UpdateMesh();

        built = runtimeMaterial != null;

        ApplyDisplayRenderers(sourceRenderer);
    }

    private void ApplyDisplayRenderers(SpriteRenderer sourceRenderer)
    {
        if (sourceRenderer == null)
            sourceRenderer = GetComponent<SpriteRenderer>();
        if (meshRenderer == null)
            meshRenderer = GetComponent<MeshRenderer>();

        // This object often has NO SpriteRenderer — image is the MeshRenderer.
        // Never hide the mesh in edit mode or Gen will blank the object.
        if (meshRenderer != null)
            meshRenderer.enabled = built;

        if (sourceRenderer != null && Application.isPlaying && built)
            sourceRenderer.enabled = false;
    }

    private List<Vector2> BuildOutline()
    {
        var result = new List<Vector2>(pointCount);

        if (sourceSprite == null)
            return MakeFallbackCircle(Vector2.one);

        if (useSpritePhysicsShape && sourceSprite.GetPhysicsShapeCount() > 0)
        {
            List<Vector2> best = null;
            float bestArea = 0f;

            for (int i = 0; i < sourceSprite.GetPhysicsShapeCount(); i++)
            {
                var path = new List<Vector2>();
                sourceSprite.GetPhysicsShape(i, path);

                float area = Mathf.Abs(ComputeArea(path));

                if (path.Count >= 3 && area > bestArea)
                {
                    best = path;
                    bestArea = area;
                }
            }

            if (best != null)
            {
                if (ComputeArea(best) < 0f) best.Reverse();
                return best;
            }
        }

        if (TryAlphaOutline(result))
            return result;

        Vector2[] vertices = sourceSprite.vertices;

        if (vertices != null && vertices.Length >= 3)
        {
            result.AddRange(ConvexHull(vertices));
            if (result.Count >= 3) return result;
        }

        return MakeFallbackCircle(sourceSprite.bounds.size);
    }

    private static List<Vector2> MakeFallbackCircle(Vector2 size)
    {
        var result = new List<Vector2>(48);
        Vector2 extents = size * 0.5f;

        for (int i = 0; i < 48; i++)
        {
            float angle = i * Mathf.PI * 2f / 48f;
            result.Add(new Vector2(
                Mathf.Cos(angle) * extents.x,
                Mathf.Sin(angle) * extents.y));
        }

        return result;
    }

    private bool TryAlphaOutline(List<Vector2> result)
    {
        if (sourceSprite == null || sourceSprite.texture == null ||
            !sourceSprite.texture.isReadable)
            return false;

        Texture2D texture = sourceSprite.texture;
        Rect rect;

        try { rect = sourceSprite.textureRect; }
        catch { return false; }

        int xMin = Mathf.Max(0, Mathf.FloorToInt(rect.xMin));
        int yMin = Mathf.Max(0, Mathf.FloorToInt(rect.yMin));
        int xMax = Mathf.Min(texture.width - 1, Mathf.CeilToInt(rect.xMax) - 1);
        int yMax = Mathf.Min(texture.height - 1, Mathf.CeilToInt(rect.yMax) - 1);

        Color32[] pixels = texture.GetPixels32();
        int width = texture.width;
        int startX = -1, startY = -1;

        for (int y = yMin; y <= yMax && startX < 0; y++)
        {
            for (int x = xMin; x <= xMax; x++)
            {
                if (IsSolid(pixels, width, texture.height, x, y) &&
                    !IsSolid(pixels, width, texture.height, x - 1, y))
                {
                    startX = x;
                    startY = y;
                    break;
                }
            }
        }

        if (startX < 0) return false;

        List<Vector2Int> contour = TraceContour(
            pixels, width, texture.height,
            startX, startY, xMin, yMin, xMax, yMax);

        if (contour == null || contour.Count < 3) return false;

        float ppu = sourceSprite.pixelsPerUnit;
        Vector2 pivot = sourceSprite.pivot;

        for (int i = 0; i < contour.Count; i++)
        {
            Vector2Int p = contour[i];
            result.Add(new Vector2(
                (p.x + 0.5f - rect.x - pivot.x) / ppu,
                (p.y + 0.5f - rect.y - pivot.y) / ppu));
        }

        if (ComputeArea(result) < 0f) result.Reverse();
        return result.Count >= 3;
    }

    private static bool IsSolid(Color32[] pixels, int width, int height, int x, int y)
    {
        if ((uint)x >= (uint)width || (uint)y >= (uint)height)
            return false;

        return pixels[y * width + x].a > 32;
    }

    private static List<Vector2Int> TraceContour(
        Color32[] pixels, int width, int height,
        int startX, int startY, int minX, int minY, int maxX, int maxY)
    {
        int[] dx = { 1, 1, 0, -1, -1, -1, 0, 1 };
        int[] dy = { 0, -1, -1, -1, 0, 1, 1, 1 };

        var contour = new List<Vector2Int>(128);
        int x = startX, y = startY, direction = 0;

        for (int guard = 0; guard < 8192; guard++)
        {
            contour.Add(new Vector2Int(x, y));
            bool moved = false;
            int first = (direction + 6) & 7;

            for (int i = 0; i < 8; i++)
            {
                int nextDirection = (first + i) & 7;
                int nx = x + dx[nextDirection];
                int ny = y + dy[nextDirection];

                if (nx < minX || nx > maxX || ny < minY || ny > maxY ||
                    !IsSolid(pixels, width, height, nx, ny))
                    continue;

                x = nx;
                y = ny;
                direction = nextDirection;
                moved = true;
                break;
            }

            if (!moved) return null;
            if (x == startX && y == startY && contour.Count >= 8) break;
        }

        if (contour.Count > 2 && contour[contour.Count - 1] == contour[0])
            contour.RemoveAt(contour.Count - 1);

        return contour.Count >= 8 ? contour : null;
    }

    private static List<Vector2> ConvexHull(Vector2[] points)
    {
        var sorted = new List<Vector2>(points);
        sorted.Sort((a, b) => a.x == b.x
            ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));

        var hull = new List<Vector2>(sorted.Count * 2);

        for (int i = 0; i < sorted.Count; i++)
        {
            while (hull.Count >= 2 &&
                Cross(hull[hull.Count - 1] - hull[hull.Count - 2],
                    sorted[i] - hull[hull.Count - 1]) <= 0f)
                hull.RemoveAt(hull.Count - 1);

            hull.Add(sorted[i]);
        }

        int lower = hull.Count;

        for (int i = sorted.Count - 2; i >= 0; i--)
        {
            while (hull.Count > lower &&
                Cross(hull[hull.Count - 1] - hull[hull.Count - 2],
                    sorted[i] - hull[hull.Count - 1]) <= 0f)
                hull.RemoveAt(hull.Count - 1);

            hull.Add(sorted[i]);
        }

        if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
        return hull;
    }

    private static float Cross(Vector2 a, Vector2 b)
    {
        return a.x * b.y - a.y * b.x;
    }

    private static float FindTopCenterArcT(
        List<Vector2> polygon, float[] lengths, float perimeter)
    {
        if (polygon == null || polygon.Count < 3 || perimeter <= 0.00001f)
            return 0f;

        float minX = polygon[0].x;
        float maxX = polygon[0].x;
        for (int i = 1; i < polygon.Count; i++)
        {
            float x = polygon[i].x;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
        }

        float cx = (minX + maxX) * 0.5f;
        float bestY = float.MinValue;
        float bestArc = 0f;
        float run = 0f;
        int n = polygon.Count;

        for (int i = 0; i < n; i++)
        {
            Vector2 a = polygon[i];
            Vector2 b = polygon[(i + 1) % n];
            float segLen = lengths[i];

            float da = a.x - cx;
            float db = b.x - cx;
            if ((da <= 0f && db >= 0f) || (da >= 0f && db <= 0f))
            {
                float dx = b.x - a.x;
                float u = Mathf.Abs(dx) > 0.00001f ? Mathf.Clamp01((cx - a.x) / dx) : 0f;
                float y = Mathf.Lerp(a.y, b.y, u);
                if (y > bestY)
                {
                    bestY = y;
                    bestArc = run + u * segLen;
                }
            }

            run += segLen;
        }

        if (bestY == float.MinValue)
        {
            run = 0f;
            for (int i = 0; i < n; i++)
            {
                if (polygon[i].y > bestY)
                {
                    bestY = polygon[i].y;
                    bestArc = run;
                }
                run += lengths[i];
            }
        }

        return Mathf.Repeat(bestArc / perimeter, 1f);
    }

    private static Vector2 SamplePolygon(
        List<Vector2> polygon, float[] lengths, float perimeter, float t)
    {
        float target = Mathf.Clamp01(t) * perimeter;

        for (int i = 0; i < polygon.Count; i++)
        {
            float length = lengths[i];

            if (target <= length || i == polygon.Count - 1)
            {
                return Vector2.Lerp(
                    polygon[i],
                    polygon[(i + 1) % polygon.Count],
                    length > 0f ? target / length : 0f);
            }

            target -= length;
        }

        return polygon[0];
    }

    private void BuildUvs()
    {
        if (meshUvs == null || rest == null)
            return;

        if (sourceSprite == null)
        {
            for (int i = 0; i < meshUvs.Length; i++)
                meshUvs[i] = Vector2.zero;
            return;
        }

        spriteVertices = sourceSprite.vertices;
        spriteUvs = sourceSprite.uv;
        spriteTriangles = sourceSprite.triangles;

        Vector2 centre = Vector2.zero;
        for (int i = 0; i < rest.Length; i++)
        {
            meshUvs[i] = SpriteUv(rest[i]);
            centre += rest[i];
        }

        if (meshUvs.Length > rest.Length && rest.Length > 0)
            meshUvs[rest.Length] = SpriteUv(centre / rest.Length);
    }

    private Vector2 SpriteUv(Vector2 point)
    {
        if (spriteVertices == null || spriteUvs == null ||
            spriteTriangles == null || spriteVertices.Length != spriteUvs.Length)
            return Vector2.zero;

        for (int i = 0; i + 2 < spriteTriangles.Length; i += 3)
        {
            int ia = spriteTriangles[i];
            int ib = spriteTriangles[i + 1];
            int ic = spriteTriangles[i + 2];

            Vector2 a = spriteVertices[ia];
            Vector2 v0 = spriteVertices[ib] - a;
            Vector2 v1 = spriteVertices[ic] - a;
            Vector2 v2 = point - a;

            float denominator = v0.x * v1.y - v1.x * v0.y;
            if (Mathf.Abs(denominator) < 0.000001f) continue;

            float wb = (v2.x * v1.y - v1.x * v2.y) / denominator;
            float wc = (v0.x * v2.y - v2.x * v0.y) / denominator;
            float wa = 1f - wb - wc;

            if (wa >= -0.002f && wb >= -0.002f && wc >= -0.002f)
                return spriteUvs[ia] * wa + spriteUvs[ib] * wb + spriteUvs[ic] * wc;
        }

        int nearest = 0;
        float best = float.MaxValue;

        for (int i = 0; i < spriteVertices.Length; i++)
        {
            float sqr = (spriteVertices[i] - point).sqrMagnitude;
            if (sqr < best)
            {
                best = sqr;
                nearest = i;
            }
        }

        return spriteUvs[nearest];
    }

    private void ApplySpriteMaterial()
    {
        if (runtimeMaterial != null) Destroy(runtimeMaterial);

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");

        if (shader == null)
        {
            Debug.LogError("SquishyRubberBody: No compatible sprite shader found.", this);
            return;
        }

        runtimeMaterial = new Material(shader) { color = tint };

        if (sourceSprite != null)
            runtimeMaterial.mainTexture = sourceSprite.texture;

        meshRenderer.sharedMaterial = runtimeMaterial;

        SpriteRenderer sourceRenderer = GetComponent<SpriteRenderer>();
        if (sourceRenderer != null)
        {
            meshRenderer.sortingLayerID = sourceRenderer.sortingLayerID;
            meshRenderer.sortingOrder = sourceRenderer.sortingOrder;
        }
    }

    private void LateUpdate()
    {
        if (built && softBodyPhysics != null && softBodyPhysics.HasNodes)
            UpdatePhysicsMesh();
    }

    private void FixedUpdate()
    {
        if (!built) return;

        if (softBodyPhysics != null && softBodyPhysics.HasNodes)
            return; // mesh is updated (interpolated) in LateUpdate

        float dt = Time.fixedDeltaTime;
        float recovery = shapeRecovery * dt * dt;

        for (int i = 0; i < positions.Length; i++)
        {
            Vector2 current = positions[i];
            positions[i] += (positions[i] - previous[i]) * damping;
            previous[i] = current;
            positions[i] += (rest[i] - positions[i]) * recovery;
        }

        for (int g = 0; g < grabActive.Length; g++)
        {
            if (grabActive[g])
                grabLocalTargets[g] =
                    (Vector2)transform.InverseTransformPoint(grabTargets[g]) + grabOffsets[g];
        }

        for (int i = 0; i < solverIterations; i++)
        {
            SolveEdges();
            SolveArea();
            SolveGrabs(dt);
            ClampStretch();
        }

        UpdateMesh();
    }
    private void SolveEdges()
    {
        float factor = stiffness / solverIterations;

        for (int i = 0; i < positions.Length; i++)
        {
            int next = (i + 1) % positions.Length;
            Vector2 delta = positions[next] - positions[i];
            float length = delta.magnitude;
            float restLength = restEdgeLengths[i];

            if (length < 0.0001f) continue;

            Vector2 correction = delta *
                ((length - restLength) / length * factor * 0.5f);

            positions[i] += correction;
            positions[next] -= correction;
        }
    }

    private void SolveArea()
    {
        float area = ComputeArea(positions);
        if (Mathf.Abs(area) < 0.00001f) return;

        float error = (restArea * volumePreservation - Mathf.Abs(area)) /
                      Mathf.Abs(area);

        error = Mathf.Clamp(error, -0.08f, 0.08f) / positions.Length;
        float sign = area >= 0f ? 1f : -1f;
        int count = positions.Length;

        for (int i = 0; i < count; i++)
        {
            Vector2 prev = positions[(i - 1 + count) % count];
            Vector2 next = positions[(i + 1) % count];

            Vector2 gradient = new Vector2(
                next.y - prev.y, prev.x - next.x) * (0.5f * sign);

            positions[i] += gradient * error;
        }
    }

    private void SolveGrabs(float dt)
    {
        float dtSquared = dt * dt;
        int count = positions.Length;

        for (int g = 0; g < grabActive.Length; g++)
        {
            if (!grabActive[g]) continue;

            Vector2 target = grabLocalTargets[g];
            int center = grabIndices[g];
            Vector2 centerRest = rest[center];

            for (int offset = -grabSpread; offset <= grabSpread; offset++)
            {
                int index = (center + offset + count) % count;
                float weight = grabWeights[Mathf.Abs(offset)];

                Vector2 desired = target + (rest[index] - centerRest);
                Vector2 error = desired - positions[index];

                Vector2 acceleration = Vector2.ClampMagnitude(
                    error * grabSpring, maxGrabAcceleration);

                positions[index] += acceleration * (dtSquared * weight);
            }
        }
    }

    private void ClampStretch()
    {
        float maxLength = Mathf.Max(0.01f, maxStretch);
        int count = positions.Length;

        for (int i = 0; i < count; i++)
        {
            int next = (i + 1) % count;
            Vector2 delta = positions[next] - positions[i];

            float length = delta.magnitude;
            float limit = restEdgeLengths[i] * maxLength;

            if (length > limit && length > 0.0001f)
            {
                Vector2 correction = delta *
                    ((length - limit) / length * 0.5f);

                positions[i] += correction;
                positions[next] -= correction;
            }
        }
    }

    public bool SetFinger(int slot, Vector2 worldPosition, bool active)
    {
        if (!built || slot < 0 || slot >= grabActive.Length)
            return false;
        if (softBodyPhysics != null && softBodyPhysics.HasNodes)
            return softBodyPhysics.SetFinger(slot, worldPosition, active);
        if (!active)
        {
            grabActive[slot] = false;
            return true;
        }

        Vector2 local = transform.InverseTransformPoint(worldPosition);

        if (!grabActive[slot])
        {
            if (!ContainsWorldPoint(worldPosition)) return false;

            int nearest = FindNearestBoundaryVertex(local);
            grabIndices[slot] = nearest;
            grabOffsets[slot] = positions[nearest] - local;
            grabActive[slot] = true;
        }

        grabTargets[slot] = worldPosition;
        return true;
    }

    private int FindNearestBoundaryVertex(Vector2 point)
    {
        int nearest = 0;
        float best = float.MaxValue;

        for (int i = 0; i < positions.Length; i++)
        {
            float sqr = (positions[i] - point).sqrMagnitude;

            if (sqr < best)
            {
                best = sqr;
                nearest = i;
            }
        }

        return nearest;
    }

    public void ApplyPress(Vector2 worldPosition, Vector2 worldDelta)
    {
        if (softBodyPhysics != null && softBodyPhysics.HasNodes)
        {
            softBodyPhysics.ApplyPress(worldPosition, worldDelta);
            return;
        }
        if (!built || pressStrength <= 0f ||
            worldDelta.sqrMagnitude < 0.000001f)
            return;

        Vector2 localPoint = transform.InverseTransformPoint(worldPosition);
        Vector2 localDelta = transform.InverseTransformVector(worldDelta);
        Vector2 center = Vector2.zero;

        for (int i = 0; i < positions.Length; i++)
            center += positions[i];

        center /= positions.Length;

        int contact = FindNearestBoundaryVertex(localPoint);
        Vector2 inward = (center - positions[contact]).normalized;
        float inwardMotion = Vector2.Dot(localDelta, inward);

        if (inwardMotion <= 0f) return;

        float displacement = Mathf.Min(
            inwardMotion * pressStrength, maxPressDisplacement);

        if (displacement <= 0f) return;

        int spread = Mathf.Clamp(pressSpread, 1, positions.Length / 2);

        for (int offset = -spread; offset <= spread; offset++)
        {
            int index = (contact + offset + positions.Length) % positions.Length;
            float normalized = (float)offset / spread;
            float weight = Mathf.Exp(-normalized * normalized * 3.5f);

            positions[index] += inward * (displacement * weight);

            if (offset != 0 && Mathf.Abs(offset) >= spread / 2)
            {
                Vector2 outward = (positions[index] - center).normalized;
                positions[index] += outward * (displacement * sideBulge * weight);
            }
        }
    }

    public bool ContainsWorldPoint(Vector2 world)
    {
        if (!built) return false;

        Vector2 local = transform.InverseTransformPoint(world);
        bool inside = false;
        int count = positions.Length;

        for (int i = 0, j = count - 1; i < count; j = i++)
        {
            Vector2 a = positions[i];
            Vector2 b = positions[j];

            if (((a.y > local.y) != (b.y > local.y)) &&
                local.x < (b.x - a.x) * (local.y - a.y) /
                (b.y - a.y + 0.000001f) + a.x)
                inside = !inside;
        }

        return inside;
    }

    private void UpdateMesh()
    {
        if (mesh == null || meshVertices == null || positions == null || positions.Length == 0)
            return;

        Vector2 min = positions[0];
        Vector2 max = positions[0];

        Vector2 centre = Vector2.zero;
        for (int i = 0; i < positions.Length; i++)
        {
            Vector2 p = positions[i];
            meshVertices[i] = p;
            centre += p;
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }

        if (meshVertices.Length > positions.Length)
            meshVertices[positions.Length] = centre / positions.Length;

        mesh.vertices = meshVertices;

        Vector2 size = max - min + Vector2.one * 0.001f;
        mesh.bounds = new Bounds(
            new Vector3((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f, 0f),
            new Vector3(size.x, size.y, 0.001f));
    }

    private void UpdatePhysicsMesh()
    {
        // Skin fine rest outline by particle shape-matching frame (keeps corners),
        // then add soft residual vs the coarse particle boundary.
        int count = positions.Length;
        int physVersion = softBodyPhysics.RestVersion;
        if (cachedSoftRest == null || cachedSoftRest.Length != count || cachedSoftRestVersion != physVersion)
        {
            if (cachedSoftRest == null || cachedSoftRest.Length != count)
                cachedSoftRest = new Vector2[count];

            for (int i = 0; i < count; i++)
                cachedSoftRest[i] = softBodyPhysics.GetRestBoundaryPoint((float)i / count);

            cachedSoftRestVersion = physVersion;
        }

        softBodyPhysics.GetShapeFrameLocal(out Vector2 _, out float cos, out float sin);

        for (int i = 0; i < count; i++)
        {
            float t = (float)i / count;

            Vector2 dr = rest[i] - cachedSoftRest[i];
            Vector2 detailOffset;
            detailOffset.x = cos * dr.x - sin * dr.y;
            detailOffset.y = sin * dr.x + cos * dr.y;

            Vector2 softNow = softBodyPhysics.GetBoundaryPointLocalFast(t);
            positions[i] = softNow + detailOffset;
        }

        UpdateMesh();
    }

    private static void ReversePolygonInPlace(Vector2[] a, Vector2[] b, Vector2[] c)
    {
        System.Array.Reverse(a);
        if (b != null) System.Array.Reverse(b);
        if (c != null) System.Array.Reverse(c);
    }

    // Build-time ear clipping. Allocates only here — never in Update/FixedUpdate.
    private static int[] TriangulatePolygon(Vector2[] polygon)
    {
        int n = polygon == null ? 0 : polygon.Length;
        if (n < 3)
            return new int[0];

        int expected = (n - 2) * 3;
        var indices = new List<int>(n);
        for (int i = 0; i < n; i++)
            indices.Add(i);

        // Drop consecutive duplicates / near-zero edges from the working ring only.
        RemoveDegenerateRingVertices(polygon, indices);

        if (indices.Count < 3)
            return BuildFanFallback(n);

        var tris = new List<int>(expected);
        int guardLimit = indices.Count * indices.Count;
        int guard = 0;

        while (indices.Count > 3 && guard < guardLimit)
        {
            guard++;
            bool clipped = false;
            int count = indices.Count;

            for (int i = 0; i < count; i++)
            {
                int iPrev = (i - 1 + count) % count;
                int iCurr = i;
                int iNext = (i + 1) % count;

                int ia = indices[iPrev];
                int ib = indices[iCurr];
                int ic = indices[iNext];

                if (!IsConvexEarTip(polygon[ia], polygon[ib], polygon[ic]))
                    continue;

                if (!IsEmptyEar(polygon, indices, iPrev, iCurr, iNext))
                    continue;

                tris.Add(ia);
                tris.Add(ib);
                tris.Add(ic);
                indices.RemoveAt(iCurr);
                clipped = true;
                break;
            }

            if (!clipped)
                break;
        }

        if (indices.Count == 3)
        {
            tris.Add(indices[0]);
            tris.Add(indices[1]);
            tris.Add(indices[2]);
        }

        if (tris.Count < 3 || (tris.Count % 3) != 0)
            return BuildFanFallback(n);

        // Incomplete clip (self-intersection / numeric stuck) — prefer partial ears only
        // when we still covered the polygon; otherwise fall back to vertex-0 fan.
        if (tris.Count < expected && indices.Count > 3)
            return BuildFanFallback(n);

        return tris.ToArray();
    }

    private static void RemoveDegenerateRingVertices(Vector2[] polygon, List<int> indices)
    {
        const float epsSq = 0.00000001f;
        bool removed = true;

        while (removed && indices.Count > 3)
        {
            removed = false;
            for (int i = 0; i < indices.Count && indices.Count > 3; i++)
            {
                int j = (i + 1) % indices.Count;
                Vector2 a = polygon[indices[i]];
                Vector2 b = polygon[indices[j]];
                if ((a - b).sqrMagnitude <= epsSq)
                {
                    indices.RemoveAt(j);
                    removed = true;
                    break;
                }
            }
        }
    }

    private static bool IsConvexEarTip(Vector2 a, Vector2 b, Vector2 c)
    {
        // CCW polygon: convex tip has positive cross (left turn).
        float cross = Cross(b - a, c - b);
        if (cross <= 0.0000001f)
            return false;

        // Reject needle-thin ears.
        float ab = (b - a).sqrMagnitude;
        float bc = (c - b).sqrMagnitude;
        float ca = (a - c).sqrMagnitude;
        return ab > 0.00000001f && bc > 0.00000001f && ca > 0.00000001f;
    }

    private static bool IsEmptyEar(
        Vector2[] polygon, List<int> indices, int iPrev, int iCurr, int iNext)
    {
        Vector2 a = polygon[indices[iPrev]];
        Vector2 b = polygon[indices[iCurr]];
        Vector2 c = polygon[indices[iNext]];

        for (int i = 0; i < indices.Count; i++)
        {
            if (i == iPrev || i == iCurr || i == iNext)
                continue;

            if (PointInTriangle(polygon[indices[i]], a, b, c))
                return false;
        }

        return true;
    }

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float c1 = Cross(b - a, p - a);
        float c2 = Cross(c - b, p - b);
        float c3 = Cross(a - c, p - c);

        bool hasNeg = (c1 < 0f) || (c2 < 0f) || (c3 < 0f);
        bool hasPos = (c1 > 0f) || (c2 > 0f) || (c3 > 0f);
        return !(hasNeg && hasPos);
    }

    private static int[] BuildFanFallback(int count)
    {
        if (count < 3)
            return new int[0];

        var tris = new int[(count - 2) * 3];
        int w = 0;
        for (int i = 1; i < count - 1; i++)
        {
            tris[w++] = 0;
            tris[w++] = i;
            tris[w++] = i + 1;
        }

        return tris;
    }

    private static float ComputeArea(IList<Vector2> polygon)
    {
        float area = 0f;

        for (int i = 0; i < polygon.Count; i++)
        {
            Vector2 a = polygon[i];
            Vector2 b = polygon[(i + 1) % polygon.Count];
            area += a.x * b.y - b.x * a.y;
        }

        return area * 0.5f;
    }

    private static float ComputeArea(Vector2[] polygon)
    {
        float area = 0f;
        int count = polygon.Length;

        for (int i = 0; i < count; i++)
        {
            Vector2 a = polygon[i];
            Vector2 b = polygon[(i + 1) % count];
            area += a.x * b.y - b.x * a.y;
        }

        return area * 0.5f;
    }
}
