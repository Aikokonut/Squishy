using UnityEngine;

/// <summary>
/// Particle soft body: Verlet + shape matching + edge/bend constraints.
/// Mesh cage via GetBoundaryDelta (SquishyRubberBody).
/// </summary>
[DisallowMultipleComponent]
public sealed class SoftBodyPhysics : MonoBehaviour
{
    private const int MaxGrabSlots = 5;
    private const int MaxGrabSpread = 3;
    private const int GrabRelStride = MaxGrabSpread * 2 + 1;

    [Header("Particles")]
    [SerializeField, Range(8, 48)] private int particleCount = 24;
    [SerializeField] private float gravityScale = 1f;
    [SerializeField, Range(0.85f, 1f)] private float velocityDamping = 0.985f;

    [Header("Shape Matching")]
    [SerializeField, Range(0f, 1f)] private float shapeStiffness = 0.45f;
    [SerializeField, Range(1, 8)] private int solverIterations = 4;

    [Header("Edges")]
    [SerializeField, Range(0f, 1f)] private float edgeCompliance = 0.35f;
    [SerializeField, Range(0f, 1f)] private float bendCompliance = 0.2f;
    [SerializeField, Range(0.2f, 1f)] private float minEdgeRatio = 0.45f;
    [SerializeField, Range(1f, 3f)] private float maxEdgeRatio = 1.75f;

    [Header("Debug Ground Plane (not Collider2D)")]
    [Tooltip("Temporary world-Y plane for quick bounce tests. Does not use Unity Collider2D.")]
    [SerializeField] private bool useGroundCollision = true;
    [Tooltip("World Y of the debug ground plane only — not general scene collision.")]
    [SerializeField] private float groundY = -4f;
    [SerializeField, Min(0.01f)] private float particleRadius = 0.08f;
    [Tooltip("Rebound from the debug ground plane only. Independent of finger press.")]
    [SerializeField, Range(0f, 1f)] private float groundBounce = 0.15f;
    [SerializeField, Range(0f, 1f)] private float groundFriction = 0.2f;

    [Header("Touch / Grab")]
    [SerializeField, Range(0f, 1f)] private float grabStiffness = 0.85f;
    [SerializeField, Range(0, MaxGrabSpread)] private int grabSpread = 1;

    [Header("Press (deformation, not drag)")]
    [SerializeField, Min(0f)] private float pressStrength = 0.85f;
    [SerializeField, Min(0f)] private float maxPressDisplacement = 0.04f;
    [SerializeField, Range(0f, 1f)] private float pressRecovery = 0.18f;
    [SerializeField, Range(1, 8)] private int pressSpread = 2;

    private Vector2[] positions;
    private Vector2[] previous;
    private Vector2[] integrateDelta;
    private Vector2[] pressBias;
    private Vector2[] restOffsets;
    private Vector2[] restLocal;
    private float[] restEdgeLengths;
    private float[] restBendLengths;
    private float[] restTurnAbs;
    private bool[] particleGrabbed;
    private Vector2 restCentroidLocal;

    // Grab: finger→primary offset + neighbor geometry relative to primary (at grab start).
    private readonly Vector2[] grabTargets = new Vector2[MaxGrabSlots];
    private readonly int[] grabIndices = new int[MaxGrabSlots];
    private readonly Vector2[] grabFingerToParticle = new Vector2[MaxGrabSlots];
    private readonly Vector2[] grabNeighborRel = new Vector2[MaxGrabSlots * GrabRelStride];
    private readonly bool[] grabActive = new bool[MaxGrabSlots];

    private SquishyRubberBody body;
    private bool generating;
    private Vector2 gravity;
    private float cachedCos = 1f;
    private float cachedSin;

    public bool HasNodes => positions != null && positions.Length >= 3;
    public int NodeCount => positions == null ? 0 : positions.Length;
    public Vector2 RestCenterLocal => restCentroidLocal;

    private void Awake()
    {
        body = GetComponent<SquishyRubberBody>();
        CacheGravity();
    }

    private void OnValidate()
    {
        CacheGravity();
    }

    private void Start()
    {
        body = GetComponent<SquishyRubberBody>();
        if (!Application.isPlaying || body == null)
            return;

        if (!body.IsBuilt)
            body.Build();

        if (!HasValidParticles())
            GenerateParticles();
    }

    private void CacheGravity()
    {
        gravity = Physics2D.gravity * gravityScale;
    }

    private bool HasValidParticles()
    {
        return positions != null
            && previous != null
            && integrateDelta != null
            && pressBias != null
            && restOffsets != null
            && restLocal != null
            && restEdgeLengths != null
            && restBendLengths != null
            && particleGrabbed != null
            && positions.Length >= 3
            && positions.Length == previous.Length
            && positions.Length == integrateDelta.Length
            && positions.Length == pressBias.Length
            && positions.Length == restOffsets.Length
            && positions.Length == restLocal.Length
            && positions.Length == restEdgeLengths.Length
            && positions.Length == restBendLengths.Length
            && positions.Length == particleGrabbed.Length;
    }

    [ContextMenu("Generate Soft Body Particles")]
    public void GenerateParticles()
    {
        if (generating)
            return;

        body = GetComponent<SquishyRubberBody>();
        if (body == null)
        {
            Debug.LogError("SoftBodyPhysics requires SquishyRubberBody.", this);
            return;
        }

        if (!body.IsBuilt)
            body.Build();

        BuildParticles();
    }

    [ContextMenu("Regenerate Soft Body Particles")]
    public void RegenerateParticles()
    {
        GenerateParticles();
    }

    private void BuildParticles()
    {
        generating = true;
        try
        {
            ClearLegacyChildren();

            int count = Mathf.Clamp(particleCount, 8, 48);
            particleCount = count;

            positions = new Vector2[count];
            previous = new Vector2[count];
            integrateDelta = new Vector2[count];
            pressBias = new Vector2[count];
            restOffsets = new Vector2[count];
            restLocal = new Vector2[count];
            restEdgeLengths = new float[count];
            restBendLengths = new float[count];
            restTurnAbs = new float[count];
            particleGrabbed = new bool[count];

            Vector2 centroidLocal = Vector2.zero;
            for (int i = 0; i < count; i++)
            {
                Vector2 local = body.GetRestPoint((float)i / count);
                restLocal[i] = local;
                centroidLocal += local;
            }

            centroidLocal /= count;
            restCentroidLocal = centroidLocal;

            Vector2 comWorld = Vector2.zero;
            for (int i = 0; i < count; i++)
            {
                Vector2 world = transform.TransformPoint(restLocal[i]);
                positions[i] = world;
                previous[i] = world;
                comWorld += world;
            }

            comWorld /= count;

            for (int i = 0; i < count; i++)
                restOffsets[i] = positions[i] - comWorld;

            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                int next2 = (i + 2) % count;
                restEdgeLengths[i] = Vector2.Distance(positions[i], positions[next]);
                restBendLengths[i] = Vector2.Distance(positions[i], positions[next2]);

                Vector2 a = positions[(i - 1 + count) % count];
                Vector2 b = positions[i];
                Vector2 c = positions[next];
                restTurnAbs[i] = Mathf.Abs(Cross(b - a, c - b));
            }

            CacheGravity();
            body.RefreshDisplayRenderers();
            Debug.Log("SoftBodyPhysics: generated " + count + " particles.", this);
        }
        finally
        {
            generating = false;
        }
    }

    private void FixedUpdate()
    {
        if (!HasValidParticles())
            return;

        float dt = Time.fixedDeltaTime;
        if (dt <= 0f)
            return;

        RecoverPress();
        Integrate(dt);
        MarkGrabbedParticles();
        ApplyGrabs(grabStiffness * 0.5f);

        for (int iter = 0; iter < solverIterations; iter++)
        {
            SolveEdges();
            SolveBends();
            SolveShapeMatching();
            SolveWinding();
        }

        ApplyGrabs(grabStiffness);
        SyncFreeParticlePrevious();
        SolveGround();
        CacheShapeRotation();
    }

    private void Integrate(float dt)
    {
        float dt2 = dt * dt;
        Vector2 accel = gravity;

        for (int i = 0; i < positions.Length; i++)
        {
            Vector2 current = positions[i];
            Vector2 velocity = (current - previous[i]) * velocityDamping;
            previous[i] = current;
            positions[i] = current + velocity + accel * dt2;
            // Velocity that must survive constraint projections (no artificial inject).
            integrateDelta[i] = positions[i] - previous[i];
        }
    }

    private void MarkGrabbedParticles()
    {
        int n = positions.Length;
        for (int i = 0; i < n; i++)
            particleGrabbed[i] = false;

        int spread = Mathf.Clamp(grabSpread, 0, MaxGrabSpread);
        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (!grabActive[g])
                continue;

            int centerIndex = grabIndices[g];
            for (int offset = -spread; offset <= spread; offset++)
            {
                int index = (centerIndex + offset + n) % n;
                particleGrabbed[index] = true;
            }
        }
    }

    private void SyncFreeParticlePrevious()
    {
        for (int i = 0; i < positions.Length; i++)
        {
            if (particleGrabbed[i])
                continue;

            // Keep Integrate velocity; discard constraint deltas from Verlet estimate.
            previous[i] = positions[i] - integrateDelta[i];
        }
    }

    private void SolveShapeMatching()
    {
        int n = positions.Length;
        Vector2 com = Vector2.zero;
        for (int i = 0; i < n; i++)
            com += positions[i];
        com /= n;

        float axx = 0f;
        float axy = 0f;
        float ayx = 0f;
        float ayy = 0f;

        for (int i = 0; i < n; i++)
        {
            Vector2 p = positions[i] - com;
            Vector2 q = restOffsets[i];
            axx += p.x * q.x;
            axy += p.x * q.y;
            ayx += p.y * q.x;
            ayy += p.y * q.y;
        }

        // Project Apq onto SO(2): R = argmin ||R - Apq|| with det(R)=+1.
        ExtractRotation(axx, axy, ayx, ayy, out float cos, out float sin);

        // COM is the live particle centroid — never rest/world origin.
        float stiffness = shapeStiffness;
        for (int i = 0; i < n; i++)
        {
            if (particleGrabbed[i])
                continue;

            Vector2 q = restOffsets[i];
            Vector2 goal;
            goal.x = cos * q.x - sin * q.y + com.x;
            goal.y = sin * q.x + cos * q.y + com.y;
            positions[i] += (goal - positions[i]) * stiffness;
        }

        cachedCos = cos;
        cachedSin = sin;
    }

    private void CacheShapeRotation()
    {
        int n = positions.Length;
        Vector2 com = Vector2.zero;
        for (int i = 0; i < n; i++)
            com += positions[i];
        com /= n;

        float axx = 0f, axy = 0f, ayx = 0f, ayy = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = positions[i] - com;
            Vector2 q = restOffsets[i];
            axx += p.x * q.x;
            axy += p.x * q.y;
            ayx += p.y * q.x;
            ayy += p.y * q.y;
        }

        ExtractRotation(axx, axy, ayx, ayy, out cachedCos, out cachedSin);
    }

    private static void ExtractRotation(
        float axx, float axy, float ayx, float ayy,
        out float cos, out float sin)
    {
        float x = axx + ayy;
        float y = ayx - axy;
        float d = Mathf.Sqrt(x * x + y * y);
        if (d > 0.0000001f)
        {
            cos = x / d;
            sin = y / d;
        }
        else
        {
            cos = 1f;
            sin = 0f;
        }
    }

    private void SolveEdges()
    {
        int n = positions.Length;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            bool grabI = particleGrabbed[i];
            bool grabJ = particleGrabbed[j];
            if (grabI && grabJ)
                continue;

            Vector2 delta = positions[j] - positions[i];
            float distSq = delta.sqrMagnitude;
            if (distSq < 0.00000001f)
                continue;

            float dist = Mathf.Sqrt(distSq);
            float rest = restEdgeLengths[i];
            float minLen = rest * minEdgeRatio;
            float maxLen = rest * maxEdgeRatio;
            // Soft pull toward rest length, hard clamp at min/max.
            float desired = Mathf.Lerp(dist, rest, edgeCompliance);
            desired = Mathf.Clamp(desired, minLen, maxLen);

            float full = (dist - desired) / dist;
            float wi = grabI ? 0f : (grabJ ? 1f : 0.5f);
            float wj = grabJ ? 0f : (grabI ? 1f : 0.5f);
            positions[i] += delta * (full * wi);
            positions[j] -= delta * (full * wj);
        }
    }

    private void SolveBends()
    {
        int n = positions.Length;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 2) % n;
            bool grabI = particleGrabbed[i];
            bool grabJ = particleGrabbed[j];
            if (grabI && grabJ)
                continue;

            Vector2 delta = positions[j] - positions[i];
            float distSq = delta.sqrMagnitude;
            if (distSq < 0.00000001f)
                continue;

            float dist = Mathf.Sqrt(distSq);
            float rest = restBendLengths[i];
            float desired = Mathf.Lerp(dist, rest, bendCompliance);
            float full = (dist - desired) / dist;
            float wi = grabI ? 0f : (grabJ ? 1f : 0.5f);
            float wj = grabJ ? 0f : (grabI ? 1f : 0.5f);
            positions[i] += delta * (full * wi);
            positions[j] -= delta * (full * wj);
        }
    }

    private void SolveWinding()
    {
        int n = positions.Length;

        // Soft, bounded turn correction — never teleport to mid+offset.
        for (int i = 0; i < n; i++)
        {
            if (particleGrabbed[i])
                continue;

            int iPrev = (i - 1 + n) % n;
            int iNext = (i + 1) % n;
            Vector2 a = positions[iPrev];
            Vector2 b = positions[i];
            Vector2 c = positions[iNext];
            float cross = Cross(b - a, c - b);

            Vector2 qa = restOffsets[iPrev];
            Vector2 qb = restOffsets[i];
            Vector2 qc = restOffsets[iNext];
            float restCross = Cross(qb - qa, qc - qb);

            if (cross * restCross >= 0f || restTurnAbs[i] < 0.00001f)
                continue;

            Vector2 ac = c - a;
            float acLenSq = ac.sqrMagnitude;
            if (acLenSq < 0.00000001f)
                continue;

            float acLen = Mathf.Sqrt(acLenSq);
            Vector2 normal = new Vector2(-ac.y, ac.x) * (1f / acLen);

            float side = Cross(ac, b - a);
            float restSide = Cross(qc - qa, qb - qa);
            if (side * restSide < 0f)
                normal = -normal;

            float edgeScale = Mathf.Max(restEdgeLengths[iPrev], restEdgeLengths[i]);
            float keep = edgeScale * 0.15f;
            Vector2 desired = (a + c) * 0.5f + normal * keep;
            Vector2 corr = desired - b;

            float maxStep = edgeScale * 0.08f;
            float corrSq = corr.sqrMagnitude;
            float maxSq = maxStep * maxStep;
            if (corrSq > maxSq && corrSq > 0.00000001f)
                corr *= maxStep / Mathf.Sqrt(corrSq);

            positions[i] += corr * 0.5f;
        }
    }

    // Debug ground plane at groundY only — not Unity Collider2D / scene collision.
    private void SolveGround()
    {
        if (!useGroundCollision)
            return;

        float minY = groundY + particleRadius;

        for (int i = 0; i < positions.Length; i++)
        {
            if (positions[i].y >= minY)
                continue;

            // Velocity from pre-correction state (after SyncFreeParticlePrevious).
            Vector2 vel = positions[i] - previous[i];
            positions[i].y = minY;

            if (vel.y < 0f)
                vel.y = -vel.y * groundBounce;

            vel.x *= 1f - groundFriction;
            previous[i] = positions[i] - vel;
            integrateDelta[i] = vel;
        }
    }

    private void ApplyGrabs(float stiffness)
    {
        if (stiffness <= 0f)
            return;

        int spread = Mathf.Clamp(grabSpread, 0, MaxGrabSpread);

        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (!grabActive[g])
                continue;

            int centerIndex = grabIndices[g];
            Vector2 primaryDesired = grabTargets[g] + grabFingerToParticle[g];

            for (int offset = -spread; offset <= spread; offset++)
            {
                int index = (centerIndex + offset + positions.Length) % positions.Length;
                Vector2 rel = grabNeighborRel[NeighborRelIndex(g, offset)];
                Vector2 desired = primaryDesired + rel;

                float w = stiffness;
                if (offset != 0)
                {
                    float t = Mathf.Abs(offset) / (float)Mathf.Max(1, spread);
                    w *= 1f - t * 0.55f;
                }

                Vector2 next = Vector2.Lerp(positions[index], desired, w);
                previous[index] += next - positions[index];
                positions[index] = next;
            }
        }
    }

    private static int NeighborRelIndex(int grabSlot, int offset)
    {
        return grabSlot * GrabRelStride + offset + MaxGrabSpread;
    }

    public Vector2 GetBoundaryPoint(float normalizedIndex)
    {
        if (!HasNodes)
            return Vector2.zero;

        float index = Mathf.Repeat(normalizedIndex, 1f) * positions.Length;
        int a = Mathf.FloorToInt(index);
        int b = (a + 1) % positions.Length;
        Vector2 world = Vector2.Lerp(positions[a], positions[b], index - a);
        return transform.InverseTransformPoint(world);
    }

    public Vector2 GetRestBoundaryPoint(float normalizedIndex)
    {
        if (restLocal == null || restLocal.Length < 3)
            return GetBoundaryPoint(normalizedIndex);

        float index = Mathf.Repeat(normalizedIndex, 1f) * restLocal.Length;
        int a = Mathf.FloorToInt(index);
        int b = (a + 1) % restLocal.Length;
        return Vector2.Lerp(restLocal[a], restLocal[b], index - a);
    }

    public Vector2 GetBoundaryDelta(float normalizedIndex)
    {
        return GetBoundaryPoint(normalizedIndex) - GetRestBoundaryPoint(normalizedIndex);
    }

    public Vector2 GetCenterLocal()
    {
        if (!HasNodes)
            return restCentroidLocal;

        Vector2 com = Vector2.zero;
        for (int i = 0; i < positions.Length; i++)
            com += positions[i];
        com /= positions.Length;
        return transform.InverseTransformPoint(com);
    }

    public Vector2 GetNodeLocal(int index)
    {
        if (!HasNodes || index < 0 || index >= positions.Length)
            return Vector2.zero;

        return transform.InverseTransformPoint(positions[index]);
    }

    public Vector2 GetMeshCenterLocal(Vector2 sourceShapeCenter)
    {
        return sourceShapeCenter + (GetCenterLocal() - restCentroidLocal);
    }

    /// <summary>
    /// Current shape-matching frame for cage skinning (local space).
    /// </summary>
    public void GetShapeFrameLocal(out Vector2 comLocal, out float cos, out float sin)
    {
        comLocal = GetCenterLocal();
        cos = cachedCos;
        sin = cachedSin;
    }

    public bool SetFinger(int slot, Vector2 worldPosition, bool active)
    {
        if (!HasNodes || slot < 0 || slot >= MaxGrabSlots)
            return false;

        if (!active)
        {
            if (grabActive[slot])
                DampAfterRelease(grabIndices[slot]);

            grabActive[slot] = false;
            return true;
        }

        if (!grabActive[slot])
        {
            int nearest = 0;
            float best = float.MaxValue;

            for (int i = 0; i < positions.Length; i++)
            {
                float sqr = (positions[i] - worldPosition).sqrMagnitude;
                if (sqr < best)
                {
                    best = sqr;
                    nearest = i;
                }
            }

            grabIndices[slot] = nearest;
            // Preserve finger→particle offset (not force particle onto finger).
            grabFingerToParticle[slot] = positions[nearest] - worldPosition;

            // Preserve neighborhood geometry relative to primary at grab start.
            for (int offset = -MaxGrabSpread; offset <= MaxGrabSpread; offset++)
            {
                int index = (nearest + offset + positions.Length) % positions.Length;
                grabNeighborRel[NeighborRelIndex(slot, offset)] =
                    positions[index] - positions[nearest];
            }

            grabActive[slot] = true;
        }

        grabTargets[slot] = worldPosition;
        return true;
    }

    /// <summary>
    /// Local indentation only. Does not drive drag (use SetFinger) and does not
    /// inject Verlet impulse. Recovery is handled by RecoverPress + shape matching.
    /// </summary>
    public void ApplyPress(Vector2 worldPosition, Vector2 worldDelta)
    {
        if (!HasValidParticles() || pressStrength <= 0f || maxPressDisplacement <= 0f)
            return;
        if (worldDelta.sqrMagnitude < 0.000001f)
            return;

        // While dragging, SetFinger owns contact — skip press to avoid double input.
        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (grabActive[g])
                return;
        }

        int nearest = 0;
        float best = float.MaxValue;
        Vector2 com = Vector2.zero;
        int n = positions.Length;

        for (int i = 0; i < n; i++)
        {
            com += positions[i];
            float sqr = (positions[i] - worldPosition).sqrMagnitude;
            if (sqr < best)
            {
                best = sqr;
                nearest = i;
            }
        }

        com /= n;
        Vector2 inward = com - positions[nearest];
        float inwardLenSq = inward.sqrMagnitude;
        if (inwardLenSq < 0.00000001f)
            return;

        inward *= 1f / Mathf.Sqrt(inwardLenSq);
        float inwardMotion = Vector2.Dot(worldDelta, inward);
        if (inwardMotion <= 0f)
            return;

        float displacement = Mathf.Min(inwardMotion * pressStrength, maxPressDisplacement);
        if (displacement <= 0f)
            return;

        int spread = Mathf.Clamp(pressSpread, 1, n / 2);
        Vector2 push = inward * displacement;

        for (int offset = -spread; offset <= spread; offset++)
        {
            int index = (nearest + offset + n) % n;
            float normalized = spread > 0 ? (float)offset / spread : 0f;
            float weight = Mathf.Exp(-normalized * normalized * 3.5f);
            Vector2 delta = push * weight;

            // Position shift with previous synced — no artificial velocity / rebound.
            positions[index] += delta;
            previous[index] += delta;
            pressBias[index] += delta;
        }
    }

    private void RecoverPress()
    {
        if (pressRecovery <= 0f)
            return;

        float rate = Mathf.Clamp01(pressRecovery);
        for (int i = 0; i < pressBias.Length; i++)
        {
            Vector2 bias = pressBias[i];
            if (bias.sqrMagnitude < 0.00000001f)
            {
                pressBias[i] = Vector2.zero;
                continue;
            }

            Vector2 removed = bias * rate;
            pressBias[i] = bias - removed;
            positions[i] -= removed;
            previous[i] -= removed;
        }
    }

    private void DampAfterRelease(int centerIndex)
    {
        if (!HasNodes)
            return;

        int spread = Mathf.Clamp(grabSpread, 0, MaxGrabSpread);
        for (int offset = -spread - 1; offset <= spread + 1; offset++)
        {
            int index = (centerIndex + offset + positions.Length) % positions.Length;
            Vector2 vel = positions[index] - previous[index];
            previous[index] = positions[index] - vel * 0.55f;
        }
    }

    private static float Cross(Vector2 a, Vector2 b)
    {
        return a.x * b.y - a.y * b.x;
    }

    private void ClearLegacyChildren()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            string name = child.name;
            if (!name.StartsWith("SoftBodyNode_") && name != "SoftBodyHub")
                continue;

            DestroyImmediate(child.gameObject);
        }
    }
}
