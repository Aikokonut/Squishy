
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class SoftBodyPhysics : MonoBehaviour
{
    [Header("Nodes")]
    [SerializeField, Range(8, 32)] private int nodeCount = 24;
    [SerializeField, Min(0.001f)] private float nodeMass = 0.08f;
    [SerializeField, Min(0.001f)] private float hubMass = 0.25f;
    [SerializeField, Min(0.001f)] private float colliderRadius = 0.1f;
    [SerializeField] private float gravityScale = 1f;

    [Header("Springs")]
    [SerializeField, Min(0f)] private float edgeFrequency = 4f;
    [SerializeField, Range(0f, 1f)] private float edgeDamping = 0.8f;
    [SerializeField, Min(0f)] private float spokeFrequency = 5f;
    [SerializeField, Min(0f)] private float oppositeFrequency = 4f;

    [Header("Volume")]
    [SerializeField, Min(0f)] private float volumeStiffness = 30f;

    [Header("Touch")]
    [SerializeField, Min(0f)] private float grabSpring = 90f;
    [SerializeField, Min(0f)] private float maxGrabForce = 180f;
    [SerializeField, Range(0, 5)] private int grabSpread = 2;

    [SerializeField, HideInInspector] private Rigidbody2D[] nodes;
    [SerializeField, HideInInspector] private Rigidbody2D hub;

    private readonly Vector2[] grabTargets = new Vector2[5];
    private readonly int[] grabIndices = new int[5];
    private readonly Vector2[] grabOffsets = new Vector2[5];
    private readonly bool[] grabActive = new bool[5];

    private SquishyRubberBody body;
    private float restArea;

    public bool HasNodes => nodes != null && nodes.Length >= 3;
    public int NodeCount => nodes == null ? 0 : nodes.Length;

    private void Awake()
    {
        body = GetComponent<SquishyRubberBody>();
    }

    [ContextMenu("Generate Soft Body Nodes")]
    public void GenerateNodes()
    {
        body = GetComponent<SquishyRubberBody>();

        if (body == null)
        {
            Debug.LogError("SoftBodyPhysics requires SquishyRubberBody.", this);
            return;
        }

        if (!body.IsBuilt)
            body.Build();

        ClearNodes();

        nodes = new Rigidbody2D[nodeCount];
        CircleCollider2D[] colliders = new CircleCollider2D[nodeCount];

        Vector2 hubLocal = Vector2.zero;
        for (int i = 0; i < nodeCount; i++)
            hubLocal += body.GetRestPoint((float)i / nodeCount);
        hubLocal /= nodeCount;

        GameObject hubObj = new GameObject("SoftBodyHub");
        hubObj.transform.SetParent(transform, false);
        hubObj.transform.localPosition = hubLocal;

        hub = hubObj.AddComponent<Rigidbody2D>();
        hub.mass = hubMass;
        hub.gravityScale = gravityScale;
        hub.interpolation = RigidbodyInterpolation2D.Interpolate;
        hub.collisionDetectionMode = CollisionDetectionMode2D.Continuous;

        CircleCollider2D hubCol = hubObj.AddComponent<CircleCollider2D>();
        hubCol.radius = colliderRadius;
        hubCol.isTrigger = true;

        for (int i = 0; i < nodeCount; i++)
        {
            GameObject obj = new GameObject("SoftBodyNode_" + i);
            obj.transform.SetParent(transform, false);
            obj.transform.localPosition = body.GetRestPoint((float)i / nodeCount);

            Rigidbody2D rb = obj.AddComponent<Rigidbody2D>();
            rb.mass = nodeMass;
            rb.gravityScale = gravityScale;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;

            CircleCollider2D col = obj.AddComponent<CircleCollider2D>();
            col.radius = colliderRadius;

            nodes[i] = rb;
            colliders[i] = col;
        }

        int half = nodeCount / 2;

        for (int i = 0; i < nodeCount; i++)
        {
            AddSpring(nodes[i], nodes[(i + 1) % nodeCount],
                edgeFrequency, edgeDamping);
            AddSpring(nodes[i], hub, spokeFrequency, edgeDamping);

            if (i < half)
                AddSpring(nodes[i], nodes[i + half],
                    oppositeFrequency, edgeDamping);
        }

        for (int i = 0; i < nodeCount; i++)
        {
            Physics2D.IgnoreCollision(colliders[i], hubCol);

            for (int j = i + 1; j < nodeCount; j++)
                Physics2D.IgnoreCollision(colliders[i], colliders[j]);
        }

        restArea = CalculateArea();
        Debug.Log("Generated " + nodeCount + " nodes + hub.", this);
    }

    private void AddSpring(Rigidbody2D a, Rigidbody2D b,
        float frequency, float damping)
    {
        SpringJoint2D joint = a.gameObject.AddComponent<SpringJoint2D>();
        joint.connectedBody = b;
        joint.autoConfigureDistance = false;
        joint.distance = Vector2.Distance(a.position, b.position);
        joint.frequency = frequency;
        joint.dampingRatio = damping;
        joint.enableCollision = false;
    }

    private void FixedUpdate()
    {

        if (!HasNodes || restArea <= 0f) return;

        float area = CalculateArea();
        float error = Mathf.Clamp((restArea - area) / restArea, -0.5f, 0.5f);
        Vector2 center = Vector2.zero;
        for (int i = 0; i < nodes.Length; i++)
            center += nodes[i].position;

        center /= nodes.Length;

        for (int i = 0; i < nodes.Length; i++)
        {
            Vector2 direction = nodes[i].position - center;
            if (direction.sqrMagnitude > 0.0001f)
                nodes[i].AddForce(direction.normalized * error * volumeStiffness);
        }

        for (int g = 0; g < grabActive.Length; g++)
        {
            if (!grabActive[g]) continue;

            int centerIndex = grabIndices[g];
            Vector2 target = grabTargets[g];

            for (int offset = -grabSpread; offset <= grabSpread; offset++)
            {
                int index = (centerIndex + offset + nodes.Length) % nodes.Length;
                Vector2 desired = target + grabOffsets[g] * offset;
                Vector2 force = (desired - nodes[index].position) * grabSpring;

                nodes[index].AddForce(
                    Vector2.ClampMagnitude(force, maxGrabForce),
                    ForceMode2D.Force);
            }
        }
    }

    public Vector2 GetBoundaryPoint(float normalizedIndex)
    {
        if (!HasNodes) return Vector2.zero;

        float index = Mathf.Repeat(normalizedIndex, 1f) * nodes.Length;
        int a = Mathf.FloorToInt(index);
        int b = (a + 1) % nodes.Length;

        Vector2 world = Vector2.Lerp(
            nodes[a].transform.position,
            nodes[b].transform.position,
            index - a);

        return transform.InverseTransformPoint(world);
    }

    public bool SetFinger(int slot, Vector2 worldPosition, bool active)
    {
        if (!HasNodes || slot < 0 || slot >= grabActive.Length)
            return false;

        if (!active)
        {
            grabActive[slot] = false;
            return true;
        }

        if (!grabActive[slot])
        {
            int nearest = 0;
            float best = float.MaxValue;

            for (int i = 0; i < nodes.Length; i++)
            {
                float sqr = ((Vector2)nodes[i].position - worldPosition).sqrMagnitude;
                if (sqr < best)
                {
                    best = sqr;
                    nearest = i;
                }
            }

            grabIndices[slot] = nearest;

            int next = (nearest + 1) % nodes.Length;
            grabOffsets[slot] =
                (nodes[next].position - nodes[nearest].position) / Mathf.Max(1, grabSpread);

            grabActive[slot] = true;
        }

        grabTargets[slot] = worldPosition;
        return true;
    }

    public void ApplyPress(Vector2 worldPosition, Vector2 worldDelta)
    {
        if (!HasNodes || worldDelta.sqrMagnitude < 0.000001f)
            return;

        int nearest = 0;
        float best = float.MaxValue;

        for (int i = 0; i < nodes.Length; i++)
        {
            float sqr = ((Vector2)nodes[i].position - worldPosition).sqrMagnitude;
            if (sqr < best)
            {
                best = sqr;
                nearest = i;
            }
        }

        nodes[nearest].AddForce(worldDelta / Time.fixedDeltaTime,
            ForceMode2D.Impulse);
    }

    private float CalculateArea()
    {
        float area = 0f;

        for (int i = 0; i < nodes.Length; i++)
        {
            Vector2 a = nodes[i].position;
            Vector2 b = nodes[(i + 1) % nodes.Length].position;
            area += a.x * b.y - b.x * a.y;
        }

        return Mathf.Abs(area) * 0.5f;
    }

    private void ClearNodes()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            string name = child.name;
            if (!name.StartsWith("SoftBodyNode_") && name != "SoftBodyHub")
                continue;

            if (Application.isPlaying)
                Destroy(child.gameObject);
            else
                DestroyImmediate(child.gameObject);
        }

        nodes = null;
        hub = null;
    }
}
