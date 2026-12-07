using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Heavy butter + JellyCar soft body:
/// - Closed boundary particle ring + symmetric JellyCar cross-links.
/// - Incompressible slime area constraint (press/squeeze -> bulge out; pull sides -> waist curves in).
/// - Press = narrow dent under the finger (constant area, neighbours bulge); Pull = wide symmetric drag.
/// - First-order proportional recovery (faster when deformed, slows near rest, zero bounce).
/// - Broadphase-culled Collider2D collision + impulses to dynamic Rigidbody2D.
/// </summary>
[DefaultExecutionOrder(-50)]
[DisallowMultipleComponent]
public sealed class SoftBodyPhysics : MonoBehaviour
{
    private const int MaxGrabSlots = 5;
    private const int MaxContacts = 2;
    private const float Tiny = 0.0000001f;
    private const float PullBlendSpeed = 8f;
    private const float GrabStretchKnee = 0.6f;

    [Header("Particles")]
    [SerializeField, Range(8, 64)] private int particleCount = 32;
    [SerializeField] private float gravityScale = 1f;
    [Tooltip("Total body mass used for heavy feel and Rigidbody2D push impulses.")]
    [SerializeField, Min(0.01f)] private float bodyMass = 2f;
    [Tooltip("Rigid motion damping per step (table friction / weight).")]
    [SerializeField, Range(0.8f, 1f)] private float linearDamping = 0.9f;
    [Tooltip("Non-rigid deformation velocity kept each step. Low = viscous butter, no wobble.")]
    [SerializeField, Range(0f, 1f)] private float internalVelocityKeep = 0.15f;
    [SerializeField, Min(1f)] private float maxParticleSpeed = 30f;
    [SerializeField, Range(2, 12)] private int solverIterations = 8;

    [Header("Shell & Thickness Links")]
    [SerializeField, Range(0f, 1f)] private float edgeStiffness = 0.9f;
    [SerializeField, Range(0.3f, 1f)] private float shellMinRatio = 0.88f;
    [SerializeField, Range(1f, 2f)] private float shellMaxRatio = 1.12f;
    [SerializeField, Range(0f, 1f)] private float bendStiffness = 0.4f;
    [SerializeField, Range(0.3f, 1f)] private float minBendRatio = 0.75f;
    [SerializeField, Range(1f, 2f)] private float maxBendRatio = 1.3f;
    [SerializeField] private bool useCrossLinks = true;
    [Tooltip("One-sided links between mirrored nodes of opposite walls. They only push apart when squeezed (no folding), never resist pulling.")]
    [SerializeField, Range(0f, 1f)] private float thicknessStiffness = 1f;
    [Tooltip("Minimum distance between linked nodes as a fraction of rest distance. Higher = rims can't be dragged through each other.")]
    [SerializeField, Range(0.2f, 0.9f)] private float thicknessMinRatio = 0.68f;

    [Header("Slime Volume (Bulge & Waist Curve)")]
    [Tooltip("Resistance to being squashed. High = pressed/walled butter bulges out elsewhere.")]
    [SerializeField, Range(0f, 1f)] private float slimeCompressStiffness = 0.95f;
    [Tooltip("Suction when pulled. High = pulling two sides makes the other two curve inward.")]
    [SerializeField, Range(0f, 1f)] private float slimeExpandStiffness = 0.9f;
    [SerializeField, Range(0.5f, 1.5f)] private float areaTargetRatio = 1f;
    [SerializeField, Range(0.005f, 0.25f)] private float slimeMaxAreaError = 0.01f;
    [SerializeField, Range(0f, 1f)] private float contactAreaWeight = 0.2f;

    [Header("Recovery (Proportional, No Bounce)")]
    [Tooltip("Higher recovery rates = stiffer, snappier return to the rest shape.")]
    [SerializeField, Min(0f)] private float recoverRateMin = 5f;
    [SerializeField, Min(0f)] private float recoverRateMax = 20f;
    [SerializeField, Min(0.01f)] private float recoverDeviationRef = 0.35f;
    [SerializeField, Range(0f, 1f)] private float grabbedRecoveryScale = 0.6f;
    [SerializeField, Range(0f, 1f)] private float releaseVelocityKeep = 0.25f;

    [Header("Touch / Symmetric Grab")]
    [SerializeField, Range(0f, 1f)] private float grabStiffness = 0.88f;
    [Tooltip("Max speed (m/s) the grabbed point follows the finger. Lower = heavier.")]
    [SerializeField, Min(1f)] private float fingerFollowSpeed = 35f;
    [Tooltip("Max distance (x rest radius) a rim can be pulled from its rest position. It resists more and more near the limit.")]
    [SerializeField, Range(0.1f, 1.5f)] private float maxGrabStretch = 0.5f;
    [Tooltip("Pull influence half-width along the perimeter (0.12 = ~24% of it). Smaller = pointier bulge.")]
    [SerializeField, Range(0.05f, 0.45f)] private float grabRadius = 0.12f;
    [Tooltip("Extra shared radius added symmetrically to all fingers on strong pulls.")]
    [SerializeField, Range(0f, 0.2f)] private float grabRadiusBoost = 0.06f;
    [SerializeField, Min(0.05f)] private float grabGrowDistance = 0.8f;
    [SerializeField, Range(0.5f, 4f)] private float grabFalloffPower = 2f;
    [SerializeField, Range(0f, 0.5f)] private float singleFingerBodyFollow = 0f;

    [Header("Press (hold to squash: rim spreads away from the finger)")]
    [Tooltip("Rim half-width used by ApplyPress() (fraction of the perimeter).")]
    [SerializeField, Range(0.03f, 0.3f)] private float pressArcRadius = 0.11f;
    [Tooltip("Max outward spread (x rest radius) of the nearest rim after holding. Nearer rim spreads more.")]
    [SerializeField, Range(0f, 0.5f)] private float pressMaxExpand = 0.12f;
    [Tooltip("How far the spread reaches (x rest radius). Larger = farther rims spread too.")]
    [SerializeField, Range(0.3f, 3f)] private float pressReach = 1f;
    [Tooltip("Allowed area growth at full press (squashed butter spreads wider).")]
    [SerializeField, Range(0f, 0.3f)] private float pressAreaGain = 0.12f;
    [Tooltip("Hold speed (1/s). Lower = needs a longer hold to reach the max spread.")]
    [SerializeField, Min(0.1f)] private float pressRate = 1.5f;
    [SerializeField, Min(0.5f)] private float pressFade = 8f;
    [Tooltip("Outward finger travel (x rest radius) after which the grab counts as a full pull.")]
    [SerializeField, Range(0.01f, 0.5f)] private float pressDragThreshold = 0.08f;
    [Tooltip("ApplyPress() only: strength and max bounded nudge (world units).")]
    [SerializeField, Min(0f)] private float pressStrength = 0.85f;
    [SerializeField, Min(0f)] private float maxPressDisplacement = 0.05f;

    [Header("Shape Smoothing (no sharp points)")]
    [Tooltip("Pulls each node toward the midpoint of its neighbours. Rounds V-shaped tips.")]
    [SerializeField, Range(0f, 0.6f)] private float smoothing = 0.25f;

    [Header("Collider2D Collision")]
    [SerializeField] private bool useColliderCollision = true;
    [SerializeField] private LayerMask collisionMask = ~0;
    [SerializeField, Min(0f)] private float collisionSkin = 0.02f;
    [SerializeField, Min(0f)] private float contactMargin = 0.06f;
    [SerializeField, Range(0f, 1f)] private float contactBounce = 0.03f;
    [SerializeField, Range(0f, 1f)] private float contactFriction = 0.15f;
    [SerializeField] private bool pushRigidbodies = true;
    [SerializeField, Min(0f)] private float rigidbodyPushScale = 1f;

    [Header("Debug Ground Plane")]
    [SerializeField] private bool useGroundCollision = false;
    [SerializeField] private float groundY = -4f;
    [SerializeField, Min(0.01f)] private float particleRadius = 0.08f;
    [SerializeField, Range(0f, 1f)] private float groundBounce = 0.1f;
    [SerializeField, Range(0f, 1f)] private float groundFriction = 0.25f;

    [Header("Debug View (JellyCar Node Links)")]
    [Tooltip("Draws nodes, shell links and JellyCar cross-links directly in Game & Scene view.")]
    [SerializeField] private bool showDebugLinks = false;
    [SerializeField] private Color edgeLinkColor = new Color(0.2f, 0.95f, 0.35f, 0.95f);
    [SerializeField] private Color crossLinkColor = new Color(1f, 0.85f, 0.2f, 0.4f);
    [SerializeField] private Color nodeColor = new Color(1f, 1f, 1f, 0.95f);
    [SerializeField, Range(0.02f, 0.35f)] private float debugNodeSize = 0.09f;

    // Serialized rest preview so Edit-mode Generate stays visible across recompiles.
    [SerializeField, HideInInspector] private Vector2[] restLocal;
    [SerializeField, HideInInspector] private int[] crossA;
    [SerializeField, HideInInspector] private int[] crossB;
    [SerializeField, HideInInspector] private Vector2 restCentroidLocal;

    // Runtime particle state (world space).
    private Vector2[] positions;
    private Vector2[] previous;
    private Vector2[] stepStart;
    private Vector2[] drawPos;
    private Vector2[] drawLocal;
    private Vector2[] restOffsets;
    private Vector2[] areaGrad;
    private Vector2[] recoverDelta;
    private float[] restEdgeLengths;
    private float[] restBendLengths;
    private float[] crossRestLengths;
    private float[] areaWeight;
    private float[] grabInfluence;
    private Vector2[] shellDelta;
    private float[] shellCount;
    private float restArea;
    private float areaSign = 1f;
    private float restRadius = 1f;
    private int restVersion;

    // Contacts.
    private int[] contactCount;
    private Vector2[] contactPoint;
    private Vector2[] contactNormal;
    private Rigidbody2D[] contactBody;
    private float[] contactPush;
    private readonly Collider2D[] broadphaseBuffer = new Collider2D[16];
    private ContactFilter2D contactFilter;

    // Symmetric grabs + Face press.
    private readonly bool[] grabActive = new bool[MaxGrabSlots];
    private readonly float[] grabArc = new float[MaxGrabSlots];
    private readonly Vector2[] grabRestAnchor = new Vector2[MaxGrabSlots];
    private readonly Vector2[] grabFinger = new Vector2[MaxGrabSlots];
    private readonly Vector2[] grabOffset = new Vector2[MaxGrabSlots];
    private readonly Vector2[] grabPoint = new Vector2[MaxGrabSlots];
    private readonly Vector2[] grabStartFinger = new Vector2[MaxGrabSlots];
    private readonly float[] grabPull = new float[MaxGrabSlots];
    private readonly bool[] grabLocked = new bool[MaxGrabSlots];
    private readonly float[] grabCreep = new float[MaxGrabSlots];
    private readonly Vector2[] grabNormal = new Vector2[MaxGrabSlots];
    private readonly Vector2[] grabErr = new Vector2[MaxGrabSlots];
    private float pressAmountNow;
    private readonly float[] grabRadiusNow = new float[MaxGrabSlots];
    private float[] grabInfl;
    private int activeGrabCount;
    private Vector2[] smoothDelta;
    private Vector2[] restLaplacian;

    // Render frame state (synchronized with drawLocal).
    private Vector2 drawComLocal;
    private float drawCos = 1f;
    private float drawSin;
    private float physCos = 1f;
    private float physSin;

    // Lightweight 1-draw-call runtime debug mesh (URP 2D compatible, zero GC).
    private GameObject debugViewObject;
    private MeshRenderer debugMeshRenderer;
    private Mesh debugMesh;
    private Material debugMaterial;
    private Vector3[] debugVertices;
    private Color32[] debugColors;
    private int[] debugIndices;

    private SquishyRubberBody body;
    private bool generating;
    private Vector2 gravity;

    public bool HasNodes => positions != null && positions.Length >= 3;
    public int NodeCount => positions == null ? 0 : positions.Length;
    public int RestVersion => restVersion;
    public Vector2 RestCenterLocal => restCentroidLocal;

    private void Awake()
    {
        body = GetComponent<SquishyRubberBody>();
        CacheSettings();
    }

    private void OnValidate()
    {
        if (recoverRateMax < recoverRateMin)
            recoverRateMax = recoverRateMin;
        CacheSettings();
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

    private void OnDestroy()
    {
        if (debugMesh != null) Destroy(debugMesh);
        if (debugMaterial != null) Destroy(debugMaterial);
        if (debugViewObject != null) Destroy(debugViewObject);
    }

    private void CacheSettings()
    {
        gravity = Physics2D.gravity * gravityScale;
        contactFilter = new ContactFilter2D();
        contactFilter.useTriggers = false;
        contactFilter.SetLayerMask(collisionMask);
    }

    private bool HasValidParticles()
    {
        if (positions == null || previous == null || stepStart == null || drawPos == null
            || drawLocal == null || restOffsets == null || restLocal == null || areaGrad == null
            || recoverDelta == null || restEdgeLengths == null || restBendLengths == null
            || areaWeight == null || grabInfluence == null || shellDelta == null
            || shellCount == null || smoothDelta == null || restLaplacian == null
            || contactCount == null || contactPoint == null || contactNormal == null
            || contactBody == null || contactPush == null || grabInfl == null)
            return false;

        int n = positions.Length;
        return n >= 4
            && previous.Length == n
            && restOffsets.Length == n
            && restLocal.Length == n
            && drawLocal.Length == n
            && grabInfl.Length == n * MaxGrabSlots;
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

            // Multiple of 4 guarantees exact top/left/bottom/right mirror symmetry.
            int n = Mathf.Clamp(((particleCount + 2) / 4) * 4, 8, 64);
            particleCount = n;

            positions = new Vector2[n];
            previous = new Vector2[n];
            stepStart = new Vector2[n];
            drawPos = new Vector2[n];
            drawLocal = new Vector2[n];
            restOffsets = new Vector2[n];
            restLocal = new Vector2[n];
            areaGrad = new Vector2[n];
            recoverDelta = new Vector2[n];
            restEdgeLengths = new float[n];
            restBendLengths = new float[n];
            areaWeight = new float[n];
            grabInfluence = new float[n];
            shellDelta = new Vector2[n];
            shellCount = new float[n];
            smoothDelta = new Vector2[n];
            restLaplacian = new Vector2[n];
            contactCount = new int[n];
            contactPoint = new Vector2[n * MaxContacts];
            contactNormal = new Vector2[n * MaxContacts];
            contactBody = new Rigidbody2D[n * MaxContacts];
            contactPush = new float[n * MaxContacts];
            grabInfl = new float[n * MaxGrabSlots];

            for (int g = 0; g < MaxGrabSlots; g++)
            {
                grabActive[g] = false;
                grabPull[g] = 0f;
                grabCreep[g] = 0f;
            }
            activeGrabCount = 0;

            Vector2 centroidLocal = Vector2.zero;
            Vector2 comWorld = Vector2.zero;
            for (int i = 0; i < n; i++)
            {
                Vector2 local = body.GetRestPoint((float)i / n);
                restLocal[i] = local;
                drawLocal[i] = local;
                centroidLocal += local;

                Vector2 world = transform.TransformPoint(local);
                positions[i] = world;
                previous[i] = world;
                stepStart[i] = world;
                drawPos[i] = world;
                comWorld += world;
            }

            centroidLocal /= n;
            comWorld /= n;
            restCentroidLocal = centroidLocal;
            drawComLocal = centroidLocal;

            float radiusSum = 0f;
            for (int i = 0; i < n; i++)
            {
                restOffsets[i] = positions[i] - comWorld;
                radiusSum += restOffsets[i].magnitude;
                areaWeight[i] = 1f;
            }
            restRadius = Mathf.Max(0.01f, radiusSum / n);

            for (int i = 0; i < n; i++)
            {
                Vector2 mid = (restOffsets[(i - 1 + n) % n] + restOffsets[(i + 1) % n]) * 0.5f;
                restLaplacian[i] = mid - restOffsets[i];
            }

            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                int next2 = (i + 2) % n;
                restEdgeLengths[i] = Vector2.Distance(positions[i], positions[next]);
                restBendLengths[i] = Vector2.Distance(positions[i], positions[next2]);
            }

            BuildSymmetricCrossLinks(n);

            float signedArea = ComputeSignedArea();
            areaSign = signedArea < 0f ? -1f : 1f;
            restArea = Mathf.Abs(signedArea);

            physCos = 1f;
            physSin = 0f;
            drawCos = 1f;
            drawSin = 0f;
            restVersion++;

            CacheSettings();
            if (Application.isPlaying)
                EnsureDebugMesh(n);

            body.RefreshDisplayRenderers();
        }
        finally
        {
            generating = false;
        }
    }

    private void BuildSymmetricCrossLinks(int n)
    {
        var listA = new List<int>(n * 2);
        var listB = new List<int>(n * 2);

        // Mirror-symmetric thickness links (no diagonals through the centre -> no centre pinch).
        // index 0 = top centre, half = bottom centre, quarter = left centre, n-quarter = right centre.
        int half = n / 2;
        int quarter = n / 4;

        // Left <-> right at the same height (keeps width / stops side walls folding together).
        for (int i = 1; i < half; i++)
            TryAddCrossLink(listA, listB, n, i, n - i);

        // Top <-> bottom at the same x.
        TryAddCrossLink(listA, listB, n, 0, half);
        for (int i = 1; i < quarter; i++)
        {
            TryAddCrossLink(listA, listB, n, i, half - i);
            TryAddCrossLink(listA, listB, n, n - i, half + i);
        }

        int count = listA.Count;
        crossA = new int[count];
        crossB = new int[count];
        crossRestLengths = new float[count];
        for (int c = 0; c < count; c++)
        {
            int a = listA[c];
            int b = listB[c];
            crossA[c] = a;
            crossB[c] = b;
            crossRestLengths[c] = Vector2.Distance(positions[a], positions[b]);
        }
    }

    private static void TryAddCrossLink(List<int> listA, List<int> listB, int n, int a, int b)
    {
        if (a == b) return;
        if (a > b) { int t = a; a = b; b = t; }

        int ringDist = Mathf.Min(b - a, n - (b - a));
        if (ringDist <= 2) return;

        for (int i = 0; i < listA.Count; i++)
        {
            if (listA[i] == a && listB[i] == b)
                return;
        }

        listA.Add(a);
        listB.Add(b);
    }

    // ------------------------------------------------------------- Step Loop

    private void FixedUpdate()
    {
        if (!HasValidParticles())
            return;

        float dt = Time.fixedDeltaTime;
        if (dt <= 0f)
            return;

        int n = positions.Length;
        int iters = Mathf.Max(2, solverIterations);
        float kEdge = IterFactor(edgeStiffness, iters);
        float kBend = IterFactor(bendStiffness, iters);
        float kCross = useCrossLinks ? IterFactor(thicknessStiffness, iters) : 0f;
        float kComp = IterFactor(slimeCompressStiffness, iters);
        float kExp = IterFactor(slimeExpandStiffness, iters);
        float kGrab = IterFactor(grabStiffness, iters);

        System.Array.Copy(positions, stepStart, n);

        Integrate(dt);
        PrepareGrabs(dt);
        ComputeShapeRotation(positions, out Vector2 _, out physCos, out physSin);
        ApplyRecovery(dt);
        GatherContacts();

        // Constant volume: pressing never scales the body, the dent displaces slime to the neighbours.
        ComputeAreaWeights();

        // Grabs -> shell/cross (order independent) -> smoothing -> slime area -> contacts.
        for (int iter = 0; iter < iters; iter++)
        {
            ApplyGrabs(kGrab, physCos, physSin);
            SolveShell(kEdge, kBend, kCross);
            SmoothShape(smoothing);
            SolveArea(kComp, kExp, areaTargetRatio + pressAreaGain * pressAmountNow);
            ProjectContacts();
        }

        ApplyRigidbodyImpulses(dt);
        UpdateVelocities(dt);
        ComputeShapeRotation(positions, out Vector2 _, out physCos, out physSin);
    }

    private void LateUpdate()
    {
        if (!HasValidParticles())
            return;

        int n = positions.Length;
        float dt = Time.fixedDeltaTime;
        float alpha = dt > 0f ? Mathf.Clamp01((Time.time - Time.fixedTime) / dt) : 1f;

        Vector2 comLocalSum = Vector2.zero;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = Vector2.Lerp(stepStart[i], positions[i], alpha);
            drawPos[i] = p;
            Vector2 lp = transform.InverseTransformPoint(p);
            drawLocal[i] = lp;
            comLocalSum += lp;
        }

        drawComLocal = comLocalSum / n;
        ComputeShapeRotation(drawPos, out Vector2 _, out drawCos, out drawSin);
        UpdateDebugMesh();
    }

    private static float IterFactor(float k, int iters)
    {
        if (k >= 0.999f) return 1f;
        if (k <= 0f) return 0f;
        return 1f - Mathf.Pow(1f - k, 1f / iters);
    }

    private void Integrate(float dt)
    {
        float dt2 = dt * dt;
        for (int i = 0; i < positions.Length; i++)
        {
            Vector2 current = positions[i];
            Vector2 velocity = (current - previous[i]) * linearDamping;
            previous[i] = current;
            positions[i] = current + velocity + gravity * dt2;
        }
    }

    // --------------------------------------------------- Grabs & Face Press

    private void PrepareGrabs(float dt)
    {
        int n = positions.Length;
        for (int i = 0; i < n; i++)
            grabInfluence[i] = 0f;

        activeGrabCount = 0;
        pressAmountNow = 0f;
        float maxTravel = 0f;
        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (!grabActive[g])
                continue;

            activeGrabCount++;
            float travel = (grabFinger[g] - grabStartFinger[g]).magnitude;
            if (travel > maxTravel)
                maxTravel = travel;
        }

        if (activeGrabCount == 0)
            return;

        // Shared pull radius -> mirrored fingers always get the same radius.
        float growDist = Mathf.Max(0.01f, grabGrowDistance * restRadius);
        float pullRadius = Mathf.Clamp(
            grabRadius + grabRadiusBoost * Mathf.Clamp01(maxTravel / growDist),
            0.04f, 0.48f);

        float threshold = Mathf.Max(0.005f, pressDragThreshold * restRadius);
        float holdGrow = 1f - Mathf.Exp(-pressRate * dt);
        float holdFade = 1f - Mathf.Exp(-pressFade * dt);
        float maxStep = fingerFollowSpeed * dt;
        float maxStretch = Mathf.Max(0.01f, maxGrabStretch * restRadius);
        float knee = maxStretch * GrabStretchKnee;
        float invN = 1f / n;

        Vector2 com = Vector2.zero;
        for (int i = 0; i < n; i++)
            com += positions[i];
        com /= n;

        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (!grabActive[g])
                continue;

            // Outward normal of the rim at the grab anchor (CCW ring).
            int idx = Mathf.RoundToInt(grabArc[g] * n) % n;
            Vector2 tangent = positions[(idx + 1) % n] - positions[(idx - 1 + n) % n];
            Vector2 outwardN = new Vector2(tangent.y, -tangent.x) * areaSign;
            float nLen = outwardN.magnitude;
            outwardN = nLen > Tiny ? outwardN / nLen : Vector2.zero;
            grabNormal[g] = outwardN;

            // Mode from travel distance only (not direction). Small travel = press; past the threshold it
            // locks to pull until release, so dragging a rim across the body never flips it back to press.
            float travel = (grabFinger[g] - grabStartFinger[g]).magnitude;
            if (travel > threshold)
                grabLocked[g] = true;
            float pullTarget = grabLocked[g] ? 1f : 0f;
            float pull = Mathf.MoveTowards(grabPull[g], pullTarget, PullBlendSpeed * dt);
            grabPull[g] = pull;

            // grabCreep = hold amount 0..1: grows while pressing, fades when pulling.
            if (pull < 0.5f)
                grabCreep[g] += (1f - grabCreep[g]) * holdGrow;
            else
                grabCreep[g] -= grabCreep[g] * holdFade;

            Vector2 desired = grabFinger[g] + grabOffset[g];
            Vector2 delta = desired - grabPoint[g];
            float len = delta.magnitude;
            if (len > maxStep && len > Tiny)
                delta *= maxStep / len;
            grabPoint[g] += delta;

            // Pull limit: free up to the knee, then it resists more and more and never passes maxStretch
            // (rubber-band feel, no hard stop). Measured from where the rest shape wants this rim.
            Vector2 rr = grabRestAnchor[g];
            Vector2 restAnchorNow;
            restAnchorNow.x = physCos * rr.x - physSin * rr.y + com.x;
            restAnchorNow.y = physSin * rr.x + physCos * rr.y + com.y;
            Vector2 stretch = grabPoint[g] - restAnchorNow;
            float stretchLen = stretch.magnitude;
            if (stretchLen > knee && stretchLen > Tiny)
            {
                float room = maxStretch - knee;
                float soft = knee + room * (1f - Mathf.Exp(-(stretchLen - knee) / room));
                grabPoint[g] = restAnchorNow + stretch * (soft / stretchLen);
            }

            float press = (1f - pull) * grabCreep[g];
            if (press > pressAmountNow)
                pressAmountNow = press;

            float radius = Mathf.Lerp(pressArcRadius, pullRadius, pull);
            grabRadiusNow[g] = radius;
            float anchorArc = grabArc[g];
            int baseIdx = g * n;

            for (int i = 0; i < n; i++)
            {
                float d = Mathf.Abs(i * invN - anchorArc);
                if (d > 0.5f) d = 1f - d;

                // The rim is only gripped while pulling; pressing never drags a rim toward the finger.
                float inf = 0f;
                if (d < radius)
                {
                    float t = d / radius;
                    inf = Mathf.Pow(Mathf.Max(0f, 1f - t * t), grabFalloffPower) * pull;
                }

                grabInfl[baseIdx + i] = inf;
                if (inf > grabInfluence[i])
                    grabInfluence[i] = inf;
            }
        }
    }

    // Bell-shaped displacement: the anchor goes to the finger, neighbours follow by their influence.
    // The held patch is NOT forced to keep its rest shape, so a pulled side bows out into a bulge
    // and a pressed spot becomes a rounded dent instead of a flat plateau.
    private void ApplyGrabs(float k, float cos, float sin)
    {
        if (k <= 0f || activeGrabCount == 0)
            return;

        int n = positions.Length;
        float bodyFollow = activeGrabCount == 1 ? singleFingerBodyFollow : 0f;

        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (!grabActive[g])
            {
                grabErr[g] = Vector2.zero;
                continue;
            }

            float f = Mathf.Repeat(grabArc[g], 1f) * n;
            int a = Mathf.FloorToInt(f) % n;
            Vector2 anchorNow = Vector2.Lerp(positions[a], positions[(a + 1) % n], f - Mathf.Floor(f));
            grabErr[g] = grabPoint[g] - anchorNow;
        }

        for (int i = 0; i < n; i++)
        {
            Vector2 sum = Vector2.zero;
            float wSum = 0f;

            for (int g = 0; g < MaxGrabSlots; g++)
            {
                if (!grabActive[g])
                    continue;

                float w = bodyFollow + (1f - bodyFollow) * grabInfl[g * n + i];
                if (w <= 0f)
                    continue;

                sum += grabErr[g] * w;
                wSum += w;
            }

            if (wSum <= 0f)
                continue;

            if (wSum > 1f)
                sum /= wSum;

            positions[i] += sum * k;
        }
    }

    public bool SetFinger(int slot, Vector2 worldPosition, bool active)
    {
        if (!HasValidParticles() || slot < 0 || slot >= MaxGrabSlots)
            return false;

        if (!active)
        {
            if (grabActive[slot])
                DampAfterRelease();

            grabActive[slot] = false;
            grabLocked[slot] = false;
            grabPull[slot] = 0f;
            grabCreep[slot] = 0f;
            return true;
        }

        if (!grabActive[slot])
        {
            float arcT = FindClosestArc(worldPosition, out Vector2 rimWorld);
            grabArc[slot] = arcT;
            grabRestAnchor[slot] = SampleRestOffset(arcT);
            grabOffset[slot] = rimWorld - worldPosition;
            grabPoint[slot] = rimWorld;
            grabStartFinger[slot] = worldPosition;
            grabLocked[slot] = false;
            grabPull[slot] = 0f;
            grabCreep[slot] = 0f;

            int baseIdx = slot * positions.Length;
            for (int i = 0; i < positions.Length; i++)
                grabInfl[baseIdx + i] = 0f;

            grabActive[slot] = true;
        }

        grabFinger[slot] = worldPosition;
        return true;
    }

    private float FindClosestArc(Vector2 worldPos, out Vector2 bestPoint)
    {
        int n = positions.Length;
        float bestSq = float.MaxValue;
        int bestSeg = 0;
        float bestT = 0f;
        bestPoint = positions[0];

        for (int i = 0; i < n; i++)
        {
            Vector2 a = positions[i];
            Vector2 b = positions[(i + 1) % n];
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            float t = lenSq > Tiny ? Mathf.Clamp01(Vector2.Dot(worldPos - a, ab) / lenSq) : 0f;
            Vector2 proj = a + ab * t;
            float sq = (worldPos - proj).sqrMagnitude;
            if (sq < bestSq)
            {
                bestSq = sq;
                bestSeg = i;
                bestT = t;
                bestPoint = proj;
            }
        }

        return Mathf.Repeat((bestSeg + bestT) / n, 1f);
    }

    private Vector2 SampleRestOffset(float normalizedArc)
    {
        int n = restOffsets.Length;
        float f = Mathf.Repeat(normalizedArc, 1f) * n;
        int a = Mathf.FloorToInt(f);
        int b = (a + 1) % n;
        return Vector2.Lerp(restOffsets[a % n], restOffsets[b], f - a);
    }

    private void DampAfterRelease()
    {
        for (int i = 0; i < positions.Length; i++)
        {
            Vector2 vel = positions[i] - previous[i];
            previous[i] = positions[i] - vel * releaseVelocityKeep;
        }
    }

    public void ApplyPress(Vector2 worldPosition, Vector2 worldDelta)
    {
        if (!HasValidParticles() || pressStrength <= 0f || maxPressDisplacement <= 0f)
            return;

        if (worldDelta.sqrMagnitude < 0.000001f)
            return;

        // Finger drives the grab while touching; ApplyPress is only for touch-less nudges.
        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (grabActive[g])
                return;
        }

        float arcT = FindClosestArc(worldPosition, out Vector2 _);
        int n = positions.Length;
        int idx = Mathf.RoundToInt(arcT * n) % n;
        Vector2 tangent = positions[(idx + 1) % n] - positions[(idx - 1 + n) % n];
        Vector2 inward = new Vector2(-tangent.y, tangent.x) * areaSign;
        float len = inward.magnitude;
        if (len < Tiny)
            return;

        inward /= len;
        float inwardMotion = Vector2.Dot(worldDelta, inward);
        if (inwardMotion <= 0f)
            return;

        float displacement = Mathf.Min(inwardMotion * pressStrength, maxPressDisplacement);
        float invN = 1f / n;
        for (int i = 0; i < n; i++)
        {
            float d = Mathf.Abs(i * invN - arcT);
            if (d > 0.5f) d = 1f - d;
            if (d >= pressArcRadius)
                continue;

            float t = d / pressArcRadius;
            Vector2 delta = inward * (displacement * (1f - t * t));
            positions[i] += delta;
            previous[i] += delta;
        }
    }

    // ------------------------------------------------------------- Recovery

    private void ApplyRecovery(float dt)
    {
        int n = positions.Length;
        ComputeShapeRotation(positions, out Vector2 com, out float cos, out float sin);

        float devRef = Mathf.Max(0.0001f, restRadius * recoverDeviationRef);

        Vector2 mean = Vector2.zero;
        for (int i = 0; i < n; i++)
        {
            Vector2 q = restOffsets[i];
            Vector2 goal;
            goal.x = cos * q.x - sin * q.y + com.x;
            goal.y = sin * q.x + cos * q.y + com.y;

            // Held finger = squash: rim goal is shifted away from the finger, nearer rim shifts more.
            if (pressAmountNow > 0.001f)
                goal += PressShift(goal);

            Vector2 toGoal = goal - positions[i];
            float dev = toGoal.magnitude;
            float rate = Mathf.Lerp(recoverRateMin, recoverRateMax, Mathf.Clamp01(dev / devRef));
            rate *= 1f - grabInfluence[i] * (1f - grabbedRecoveryScale);
            Vector2 step = toGoal * (1f - Mathf.Exp(-rate * dt));
            recoverDelta[i] = step;
            mean += step;
        }

        mean /= n;
        for (int i = 0; i < n; i++)
        {
            Vector2 s = recoverDelta[i] - mean;
            positions[i] += s;
            // Shift previous alongside positions -> pure first-order viscoelastic creep (zero bounce).
            previous[i] += s;
        }
    }

    // Outward shift of a rest-goal point caused by held (pressing) fingers. Gaussian falloff with distance
    // to the finger -> different press positions spread the rim by different amounts.
    private Vector2 PressShift(Vector2 goal)
    {
        float maxExpand = pressMaxExpand * restRadius;
        float reach = Mathf.Max(0.01f, pressReach * restRadius);
        float invReachSq = 1f / (reach * reach);
        Vector2 shift = Vector2.zero;

        for (int g = 0; g < MaxGrabSlots; g++)
        {
            if (!grabActive[g])
                continue;

            float press = (1f - grabPull[g]) * grabCreep[g];
            if (press <= 0.001f)
                continue;

            Vector2 diff = goal - grabFinger[g];
            float dSq = diff.sqrMagnitude;
            if (dSq < Tiny)
                continue;

            float d = Mathf.Sqrt(dSq);
            shift += diff * (maxExpand * press * Mathf.Exp(-dSq * invReachSq) / d);
        }

        return shift;
    }

    private void ComputeShapeRotation(Vector2[] pts, out Vector2 com, out float cos, out float sin)
    {
        int n = pts.Length;
        com = Vector2.zero;
        for (int i = 0; i < n; i++)
            com += pts[i];
        com /= n;

        float axx = 0f, axy = 0f, ayx = 0f, ayy = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = pts[i] - com;
            Vector2 q = restOffsets[i];
            axx += p.x * q.x;
            axy += p.x * q.y;
            ayx += p.y * q.x;
            ayy += p.y * q.y;
        }

        float x = axx + ayy;
        float y = ayx - axy;
        float d = Mathf.Sqrt(x * x + y * y);
        if (d > Tiny)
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

    // ----------------------------------------------------------- Constraints

    // Jacobi style: every link reads the same positions and corrections are applied together,
    // so top/bottom and left/right are treated identically (no order-dependent asymmetry).
    private void SolveShell(float kEdge, float kBend, float kCross)
    {
        int n = positions.Length;
        for (int i = 0; i < n; i++)
        {
            shellDelta[i] = Vector2.zero;
            shellCount[i] = 0f;
        }

        for (int i = 0; i < n; i++)
            AccumulatePair(i, (i + 1) % n, restEdgeLengths[i], kEdge, shellMinRatio, shellMaxRatio);

        for (int i = 0; i < n; i++)
            AccumulatePair(i, (i + 2) % n, restBendLengths[i], kBend, minBendRatio, maxBendRatio);

        if (kCross > 0f && crossA != null && crossRestLengths != null)
        {
            for (int c = 0; c < crossRestLengths.Length; c++)
                AccumulateThickness(crossA[c], crossB[c], crossRestLengths[c], kCross, thicknessMinRatio);
        }

        for (int i = 0; i < n; i++)
        {
            if (shellCount[i] <= 0f)
                continue;
            positions[i] += shellDelta[i] / Mathf.Max(1f, shellCount[i] * 0.5f);
        }
    }

    private void AccumulatePair(int i, int j, float rest, float k, float minRatio, float maxRatio)
    {
        if (k <= 0f)
            return;

        Vector2 delta = positions[j] - positions[i];
        float distSq = delta.sqrMagnitude;
        if (distSq < 0.00000001f)
            return;

        float dist = Mathf.Sqrt(distSq);
        float desired = dist + (rest - dist) * k;
        desired = Mathf.Clamp(desired, rest * minRatio, rest * maxRatio);

        float wi = 1f - 0.85f * grabInfluence[i];
        float wj = 1f - 0.85f * grabInfluence[j];
        float wSum = wi + wj;
        if (wSum < Tiny)
            return;

        Vector2 corr = delta * ((dist - desired) / (dist * wSum));
        shellDelta[i] += corr * wi;
        shellDelta[j] -= corr * wj;
        shellCount[i] += 1f;
        shellCount[j] += 1f;
    }

    // One-sided: acts only when the two nodes are closer than rest * minRatio. Never resists stretching.
    private void AccumulateThickness(int i, int j, float rest, float k, float minRatio)
    {
        Vector2 delta = positions[j] - positions[i];
        float distSq = delta.sqrMagnitude;
        float minDist = rest * minRatio;
        if (distSq >= minDist * minDist)
            return;

        float dist = Mathf.Sqrt(distSq);
        Vector2 dir;
        if (dist > 0.0001f)
            dir = delta / dist;
        else
            dir = (restOffsets[j] - restOffsets[i]).normalized;

        // Full weight for both ends (even a gripped rim): fingers must not push a rim through the other side.
        const float wi = 1f;
        const float wj = 1f;
        float wSum = wi + wj;

        // Push apart toward minDist (full strength k: this is a hard-ish floor, not a spring).
        Vector2 corr = dir * ((minDist - dist) * k / wSum);
        shellDelta[i] -= corr * wi;
        shellDelta[j] += corr * wj;
        shellCount[i] += 1f;
        shellCount[j] += 1f;
    }

    // Keeps the curvature of the rest outline (round corners) but removes new sharp tips:
    // each node is pulled so its offset to the neighbour midpoint matches the rotated rest offset.
    private void SmoothShape(float k)
    {
        if (k <= 0f)
            return;

        int n = positions.Length;
        float cos = physCos;
        float sin = physSin;

        for (int i = 0; i < n; i++)
        {
            Vector2 mid = (positions[(i - 1 + n) % n] + positions[(i + 1) % n]) * 0.5f;
            Vector2 lapNow = mid - positions[i];
            Vector2 lr = restLaplacian[i];
            Vector2 lapRest;
            lapRest.x = cos * lr.x - sin * lr.y;
            lapRest.y = sin * lr.x + cos * lr.y;

            float w = k * (1f - 0.8f * grabInfluence[i]);
            smoothDelta[i] = (lapNow - lapRest) * w;
        }

        for (int i = 0; i < n; i++)
            positions[i] += smoothDelta[i];
    }

    private float ComputeSignedArea()
    {
        int n = positions.Length;
        Vector2 o = positions[0];
        float a = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = positions[i] - o;
            Vector2 q = positions[(i + 1) % n] - o;
            a += p.x * q.y - p.y * q.x;
        }
        return a * 0.5f;
    }

    private void ComputeAreaWeights()
    {
        float groundLimit = groundY + particleRadius + 0.02f;
        int n = positions.Length;
        for (int i = 0; i < n; i++)
        {
            // Pulled nodes keep the finger shape; free nodes absorb the volume change.
            float w = 1f - 0.92f * grabInfluence[i];

            bool touching = contactCount[i] > 0
                || (useGroundCollision && positions[i].y <= groundLimit);
            if (touching)
                w *= contactAreaWeight;

            areaWeight[i] = w;
        }
    }

    private void SolveArea(float kComp, float kExp, float targetRatio)
    {
        if (restArea < Tiny)
            return;

        int n = positions.Length;
        float area = ComputeSignedArea() * areaSign;
        float target = restArea * targetRatio;
        float c = area - target;
        float absC = Mathf.Abs(c);
        float k = c < 0f ? kComp : kExp;
        float eff = Mathf.Max(absC * k, absC - target * slimeMaxAreaError);
        if (eff < Tiny)
            return;
        if (c < 0f)
            eff = -eff;

        float denom = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector2 prev = positions[(i - 1 + n) % n];
            Vector2 next = positions[(i + 1) % n];
            Vector2 g;
            g.x = 0.5f * areaSign * (next.y - prev.y);
            g.y = 0.5f * areaSign * (prev.x - next.x);
            areaGrad[i] = g;
            denom += areaWeight[i] * g.sqrMagnitude;
        }

        if (denom < Tiny)
            return;

        float lambda = -eff / denom;
        for (int i = 0; i < n; i++)
            positions[i] += areaGrad[i] * (lambda * areaWeight[i]);
    }

    // ------------------------------------------------------------ Collisions

    private bool IsOwnCollider(Collider2D c)
    {
        return c.transform.IsChildOf(transform);
    }

    private void GatherContacts()
    {
        int n = positions.Length;
        for (int i = 0; i < n; i++)
            contactCount[i] = 0;

        if (!useColliderCollision)
            return;

        float queryRadius = collisionSkin + contactMargin;

        // Single AABB broadphase query for the whole body instead of N OverlapCircles.
        Vector2 min = positions[0];
        Vector2 max = positions[0];
        for (int i = 1; i < n; i++)
        {
            Vector2 p = positions[i];
            if (p.x < min.x) min.x = p.x;
            if (p.y < min.y) min.y = p.y;
            if (p.x > max.x) max.x = p.x;
            if (p.y > max.y) max.y = p.y;
        }
        min -= new Vector2(queryRadius, queryRadius);
        max += new Vector2(queryRadius, queryRadius);

        int broadHits = Physics2D.OverlapArea(min, max, contactFilter, broadphaseBuffer);
        if (broadHits <= 0)
            return;

        float querySq = queryRadius * queryRadius;
        for (int h = 0; h < broadHits; h++)
        {
            Collider2D c = broadphaseBuffer[h];
            if (c == null || IsOwnCollider(c))
                continue;

            Bounds cb = c.bounds;
            float minX = cb.min.x - queryRadius;
            float maxX = cb.max.x + queryRadius;
            float minY = cb.min.y - queryRadius;
            float maxY = cb.max.y + queryRadius;

            Rigidbody2D rb = c.attachedRigidbody;
            Rigidbody2D dynRb = rb != null && rb.bodyType != RigidbodyType2D.Static ? rb : null;

            for (int i = 0; i < n; i++)
            {
                int count = contactCount[i];
                if (count >= MaxContacts)
                    continue;

                Vector2 p = positions[i];
                if (p.x < minX || p.x > maxX || p.y < minY || p.y > maxY)
                    continue;

                Vector2 closest = c.ClosestPoint(p);
                Vector2 diff = p - closest;
                float dSq = diff.sqrMagnitude;
                if (dSq > querySq)
                    continue;

                Vector2 normal;
                if (dSq > 0.00000001f)
                {
                    normal = diff / Mathf.Sqrt(dSq);
                }
                else if (!ResolveInside(c, i, out closest, out normal))
                {
                    continue;
                }

                int idx = i * MaxContacts + count;
                contactPoint[idx] = closest;
                contactNormal[idx] = normal;
                contactPush[idx] = 0f;
                contactBody[idx] = dynRb;
                contactCount[i] = count + 1;
            }
        }
    }

    private bool ResolveInside(Collider2D c, int index, out Vector2 surface, out Vector2 normal)
    {
        Vector2 prev = previous[index];
        if (!c.OverlapPoint(prev))
        {
            Vector2 closest = c.ClosestPoint(prev);
            Vector2 diff = prev - closest;
            float d = diff.magnitude;
            if (d > 0.0001f)
            {
                surface = closest;
                normal = diff / d;
                return true;
            }
        }

        Vector2 p = positions[index];
        Bounds b = c.bounds;
        float right = b.max.x - p.x;
        float left = p.x - b.min.x;
        float up = b.max.y - p.y;
        float down = p.y - b.min.y;

        float best = right;
        normal = Vector2.right;
        if (left < best) { best = left; normal = Vector2.left; }
        if (up < best) { best = up; normal = Vector2.up; }
        if (down < best) { best = down; normal = Vector2.down; }

        surface = p + normal * Mathf.Max(0f, best);
        return best >= 0f;
    }

    private void ProjectContacts()
    {
        int n = positions.Length;
        for (int i = 0; i < n; i++)
        {
            int count = contactCount[i];
            for (int s = 0; s < count; s++)
            {
                int idx = i * MaxContacts + s;
                Vector2 normal = contactNormal[idx];
                float d = Vector2.Dot(positions[i] - contactPoint[idx], normal) - collisionSkin;
                if (d >= 0f)
                    continue;

                positions[i] -= normal * d;
                if (contactBody[idx] != null)
                    contactPush[idx] -= d;
            }
        }

        if (!useGroundCollision)
            return;

        float minY = groundY + particleRadius;
        for (int i = 0; i < n; i++)
        {
            if (positions[i].y < minY)
                positions[i].y = minY;
        }
    }

    private void ApplyRigidbodyImpulses(float dt)
    {
        if (!pushRigidbodies || !useColliderCollision || rigidbodyPushScale <= 0f)
            return;

        int n = positions.Length;
        float particleMass = bodyMass / n;

        for (int i = 0; i < n; i++)
        {
            int count = contactCount[i];
            for (int s = 0; s < count; s++)
            {
                int idx = i * MaxContacts + s;
                Rigidbody2D rb = contactBody[idx];
                float push = contactPush[idx];
                if (rb == null || push <= 0f || rb.bodyType != RigidbodyType2D.Dynamic)
                    continue;

                float rbMass = Mathf.Max(0.0001f, rb.mass);
                float reduced = particleMass * rbMass / (particleMass + rbMass);
                float speed = Mathf.Min(push / dt, maxParticleSpeed);
                Vector2 impulse = -contactNormal[idx] * (reduced * speed * rigidbodyPushScale);
                rb.AddForceAtPosition(impulse, contactPoint[idx], ForceMode2D.Impulse);
            }
        }
    }

    // -------------------------------------------------------------- Velocity

    private void UpdateVelocities(float dt)
    {
        int n = positions.Length;
        Vector2 com = Vector2.zero;
        Vector2 vCom = Vector2.zero;
        for (int i = 0; i < n; i++)
        {
            com += positions[i];
            vCom += positions[i] - previous[i];
        }
        com /= n;
        vCom /= n;

        float num = 0f;
        float den = 0f;
        for (int i = 0; i < n; i++)
        {
            Vector2 r = positions[i] - com;
            Vector2 v = positions[i] - previous[i];
            num += r.x * v.y - r.y * v.x;
            den += r.sqrMagnitude;
        }

        float omega = den > Tiny ? num / den : 0f;
        float maxStep = maxParticleSpeed * dt;
        float maxStepSq = maxStep * maxStep;
        float groundLimit = groundY + particleRadius + 0.001f;

        for (int i = 0; i < n; i++)
        {
            Vector2 r = positions[i] - com;
            Vector2 v = positions[i] - previous[i];
            Vector2 rigid;
            rigid.x = vCom.x - omega * r.y;
            rigid.y = vCom.y + omega * r.x;
            v = rigid + (v - rigid) * internalVelocityKeep;

            float sq = v.sqrMagnitude;
            if (sq > maxStepSq)
                v *= maxStep / Mathf.Sqrt(sq);

            int count = contactCount[i];
            for (int s = 0; s < count; s++)
            {
                int idx = i * MaxContacts + s;
                Vector2 normal = contactNormal[idx];
                if (Vector2.Dot(positions[i] - contactPoint[idx], normal) - collisionSkin > 0.005f)
                    continue;

                Rigidbody2D rb = contactBody[idx];
                Vector2 vBody = rb != null ? rb.GetPointVelocity(positions[i]) * dt : Vector2.zero;
                Vector2 rel = v - vBody;
                float vn = Vector2.Dot(rel, normal);
                if (vn < 0f)
                    rel -= normal * (vn * (1f + contactBounce));

                Vector2 tangent = rel - normal * Vector2.Dot(rel, normal);
                rel -= tangent * contactFriction;
                v = vBody + rel;
            }

            if (useGroundCollision && positions[i].y <= groundLimit)
            {
                if (v.y < 0f)
                    v.y = -v.y * groundBounce;
                v.x *= 1f - groundFriction;
            }

            previous[i] = positions[i] - v;
        }
    }

    // --------------------------------------------------------------- Queries

    private static Vector2 CatmullRom(Vector2[] pts, float normalizedIndex)
    {
        int n = pts.Length;
        float f = Mathf.Repeat(normalizedIndex, 1f) * n;
        int a = Mathf.FloorToInt(f);
        float u = f - a;
        a %= n;

        Vector2 p0 = pts[(a - 1 + n) % n];
        Vector2 p1 = pts[a];
        Vector2 p2 = pts[(a + 1) % n];
        Vector2 p3 = pts[(a + 2) % n];

        float u2 = u * u;
        float u3 = u2 * u;
        return 0.5f * (2f * p1
            + (p2 - p0) * u
            + (2f * p0 - 5f * p1 + 4f * p2 - p3) * u2
            + (3f * p1 - p0 - 3f * p2 + p3) * u3);
    }

    public Vector2 GetBoundaryPointLocalFast(float normalizedIndex)
    {
        if (drawLocal != null && drawLocal.Length >= 3)
            return CatmullRom(drawLocal, normalizedIndex);
        return GetBoundaryPoint(normalizedIndex);
    }

    public Vector2 GetBoundaryPoint(float normalizedIndex)
    {
        if (!HasNodes)
            return Vector2.zero;

        if (Application.isPlaying && drawLocal != null && drawLocal.Length == positions.Length)
            return CatmullRom(drawLocal, normalizedIndex);

        return transform.InverseTransformPoint(CatmullRom(positions, normalizedIndex));
    }

    public Vector2 GetRestBoundaryPoint(float normalizedIndex)
    {
        if (restLocal == null || restLocal.Length < 3)
            return GetBoundaryPoint(normalizedIndex);

        return CatmullRom(restLocal, normalizedIndex);
    }

    public Vector2 GetBoundaryDelta(float normalizedIndex)
    {
        return GetBoundaryPoint(normalizedIndex) - GetRestBoundaryPoint(normalizedIndex);
    }

    public Vector2 GetCenterLocal()
    {
        if (!HasNodes)
            return restCentroidLocal;

        if (Application.isPlaying)
            return drawComLocal;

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

        if (Application.isPlaying && drawLocal != null && drawLocal.Length == positions.Length)
            return drawLocal[index];

        return transform.InverseTransformPoint(positions[index]);
    }

    public Vector2 GetMeshCenterLocal(Vector2 sourceShapeCenter)
    {
        return sourceShapeCenter + (GetCenterLocal() - restCentroidLocal);
    }

    public void GetShapeFrameLocal(out Vector2 comLocal, out float cos, out float sin)
    {
        if (Application.isPlaying && HasNodes)
        {
            comLocal = drawComLocal;
            cos = drawCos;
            sin = drawSin;
            return;
        }

        comLocal = GetCenterLocal();
        cos = physCos;
        sin = physSin;
    }

    // ----------------------------------------- Runtime JellyCar Debug Overlay

    private void EnsureDebugMesh(int n)
    {
        int crossLen = crossA != null ? crossA.Length : 0;
        int segmentCount = n + crossLen + n * 4;
        int vertCount = segmentCount * 2;

        if (debugViewObject == null)
        {
            debugViewObject = new GameObject("SoftBodyDebugView");
            debugViewObject.hideFlags = HideFlags.DontSave;
            debugViewObject.transform.SetParent(transform, false);

            MeshFilter mf = debugViewObject.AddComponent<MeshFilter>();
            debugMeshRenderer = debugViewObject.AddComponent<MeshRenderer>();

            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");

            if (shader != null)
            {
                debugMaterial = new Material(shader) { hideFlags = HideFlags.DontSave };
                debugMeshRenderer.sharedMaterial = debugMaterial;
            }

            MeshRenderer bodyRenderer = GetComponent<MeshRenderer>();
            if (bodyRenderer != null)
            {
                debugMeshRenderer.sortingLayerID = bodyRenderer.sortingLayerID;
                debugMeshRenderer.sortingOrder = bodyRenderer.sortingOrder + 2;
            }

            debugMesh = new Mesh { name = "SoftBodyDebugLines", hideFlags = HideFlags.DontSave };
            debugMesh.MarkDynamic();
            mf.sharedMesh = debugMesh;
        }

        if (debugVertices == null || debugVertices.Length != vertCount)
        {
            debugVertices = new Vector3[vertCount];
            debugColors = new Color32[vertCount];
            debugIndices = new int[vertCount];
            for (int i = 0; i < vertCount; i++)
                debugIndices[i] = i;

            debugMesh.Clear();
            debugMesh.vertices = debugVertices;
            debugMesh.colors32 = debugColors;
            debugMesh.SetIndices(debugIndices, MeshTopology.Lines, 0, false);
        }
    }

    private void UpdateDebugMesh()
    {
        if (debugMeshRenderer == null)
        {
            if (showDebugLinks && HasValidParticles())
                EnsureDebugMesh(positions.Length);
            else
                return;
        }

        debugMeshRenderer.enabled = showDebugLinks;
        if (!showDebugLinks || debugVertices == null)
            return;

        int n = drawLocal.Length;
        int crossLen = (useCrossLinks && crossA != null) ? crossA.Length : 0;
        int expectedVerts = (n + ((crossA != null ? crossA.Length : 0)) + n * 4) * 2;
        if (debugVertices.Length != expectedVerts)
            EnsureDebugMesh(n);

        int v = 0;
        Color32 cEdge = edgeLinkColor;
        Color32 cCross = useCrossLinks ? (Color32)crossLinkColor : new Color32(0, 0, 0, 0);

        // 1. JellyCar internal cross-links.
        int totalCrossSlots = crossA != null ? crossA.Length : 0;
        for (int c = 0; c < totalCrossSlots; c++)
        {
            if (c < crossLen)
            {
                Vector2 a = drawLocal[crossA[c]];
                Vector2 b = drawLocal[crossB[c]];
                debugVertices[v] = new Vector3(a.x, a.y, -0.01f);
                debugColors[v++] = cCross;
                debugVertices[v] = new Vector3(b.x, b.y, -0.01f);
                debugColors[v++] = cCross;
            }
            else
            {
                debugVertices[v] = Vector3.zero;
                debugColors[v++] = cCross;
                debugVertices[v] = Vector3.zero;
                debugColors[v++] = cCross;
            }
        }

        // 2. Outer shell links.
        for (int i = 0; i < n; i++)
        {
            Vector2 a = drawLocal[i];
            Vector2 b = drawLocal[(i + 1) % n];
            debugVertices[v] = new Vector3(a.x, a.y, -0.02f);
            debugColors[v++] = cEdge;
            debugVertices[v] = new Vector3(b.x, b.y, -0.02f);
            debugColors[v++] = cEdge;
        }

        // 3. Node diamonds (glow red when influenced by finger/press).
        float scale = Mathf.Max(0.01f, Mathf.Abs(transform.lossyScale.x));
        float r = debugNodeSize / scale;

        for (int i = 0; i < n; i++)
        {
            Vector2 p = drawLocal[i];
            float heat = grabInfluence[i];
            Color32 cn = Color.Lerp(nodeColor, Color.red, heat);

            Vector3 top = new Vector3(p.x, p.y + r, -0.03f);
            Vector3 right = new Vector3(p.x + r, p.y, -0.03f);
            Vector3 bottom = new Vector3(p.x, p.y - r, -0.03f);
            Vector3 left = new Vector3(p.x - r, p.y, -0.03f);

            debugVertices[v] = top; debugColors[v++] = cn;
            debugVertices[v] = right; debugColors[v++] = cn;
            debugVertices[v] = right; debugColors[v++] = cn;
            debugVertices[v] = bottom; debugColors[v++] = cn;
            debugVertices[v] = bottom; debugColors[v++] = cn;
            debugVertices[v] = left; debugColors[v++] = cn;
            debugVertices[v] = left; debugColors[v++] = cn;
            debugVertices[v] = top; debugColors[v++] = cn;
        }

        debugMesh.vertices = debugVertices;
        debugMesh.colors32 = debugColors;
        debugMesh.RecalculateBounds();
    }

#if UNITY_EDITOR
    private void OnDrawGizmos()
    {
        if (!showDebugLinks)
            return;

        // During Play mode, SoftBodyDebugView already draws in both Game & Scene view.
        if (Application.isPlaying && debugMeshRenderer != null && debugMeshRenderer.enabled)
            return;

        if (restLocal == null || restLocal.Length < 4)
            return;

        int n = restLocal.Length;
        if (useCrossLinks && crossA != null && crossB != null)
        {
            Gizmos.color = crossLinkColor;
            int count = Mathf.Min(crossA.Length, crossB.Length);
            for (int c = 0; c < count; c++)
            {
                if (crossA[c] < n && crossB[c] < n)
                {
                    Gizmos.DrawLine(
                        transform.TransformPoint(restLocal[crossA[c]]),
                        transform.TransformPoint(restLocal[crossB[c]]));
                }
            }
        }

        Gizmos.color = edgeLinkColor;
        for (int i = 0; i < n; i++)
        {
            Vector3 a = transform.TransformPoint(restLocal[i]);
            Vector3 b = transform.TransformPoint(restLocal[(i + 1) % n]);
            Gizmos.DrawLine(a, b);
        }

        Gizmos.color = nodeColor;
        float r = debugNodeSize;
        for (int i = 0; i < n; i++)
        {
            Vector3 p = transform.TransformPoint(restLocal[i]);
            Vector3 top = p + new Vector3(0f, r, 0f);
            Vector3 right = p + new Vector3(r, 0f, 0f);
            Vector3 bottom = p - new Vector3(0f, r, 0f);
            Vector3 left = p - new Vector3(r, 0f, 0f);
            Gizmos.DrawLine(top, right);
            Gizmos.DrawLine(right, bottom);
            Gizmos.DrawLine(bottom, left);
            Gizmos.DrawLine(left, top);
        }
    }
#endif

    private void ClearLegacyChildren()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            string childName = child.name;
            if (!childName.StartsWith("SoftBodyNode_") && childName != "SoftBodyHub")
                continue;

            DestroyImmediate(child.gameObject);
        }
    }
}
