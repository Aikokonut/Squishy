using UnityEngine;

[DisallowMultipleComponent]
public sealed class SquishyRubberTouch : MonoBehaviour
{
    [SerializeField] private SquishyRubberBody body;
    [SerializeField, Range(1, 5)] private int maxFingers = 2;
    [SerializeField] private Camera inputCamera;

    private readonly int[] fingerIds = { int.MinValue, int.MinValue, int.MinValue, int.MinValue, int.MinValue };
    private readonly bool[] active = new bool[5];
    private readonly Vector2[] lastPositions = new Vector2[5];
    private const int MouseId = -100;

    private void Awake()
    {
        if (body == null) body = GetComponent<SquishyRubberBody>();
        if (inputCamera == null) inputCamera = Camera.main;
    }

    private void Update()
    {
        if (body == null || !body.IsBuilt) return;
        if (inputCamera == null) inputCamera = Camera.main;
        if (inputCamera == null) return;

        if (Input.touchCount > 0)
        {
            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch touch = Input.GetTouch(i);
                Vector2 world = ScreenToWorld(touch.position);
                if (touch.phase == TouchPhase.Began) Begin(touch.fingerId, world);
                else if (touch.phase == TouchPhase.Moved || touch.phase == TouchPhase.Stationary) Move(touch.fingerId, world);
                else if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled) End(touch.fingerId);
            }
        }
        else
        {
            if (Input.GetMouseButtonDown(0)) Begin(MouseId, ScreenToWorld(Input.mousePosition));
            if (Input.GetMouseButton(0)) Move(MouseId, ScreenToWorld(Input.mousePosition));
            if (Input.GetMouseButtonUp(0)) End(MouseId);
        }
    }

    private void Begin(int id, Vector2 world)
    {
        if (!body.ContainsWorldPoint(world)) return;
        for (int i = 0; i < maxFingers; i++)
        {
            if (active[i]) continue;
            if (!body.SetFinger(i, world, true)) return;
            active[i] = true;
            fingerIds[i] = id;
            lastPositions[i] = world;
            return;
        }
    }

    private void Move(int id, Vector2 world)
    {
        for (int i = 0; i < maxFingers; i++)
        {
            if (active[i] && fingerIds[i] == id)
            {
                Vector2 delta = world - lastPositions[i];
                body.ApplyPress(world, delta);
                body.SetFinger(i, world, true);
                lastPositions[i] = world;
                return;
            }
        }
    }

    private void End(int id)
    {
        for (int i = 0; i < maxFingers; i++)
        {
            if (!active[i] || fingerIds[i] != id) continue;
            active[i] = false;
            fingerIds[i] = int.MinValue;
            lastPositions[i] = Vector2.zero;
            body.SetFinger(i, Vector2.zero, false);
            return;
        }
    }

    private Vector2 ScreenToWorld(Vector2 screen)
    {
        float depth = -inputCamera.transform.position.z + transform.position.z;
        Vector3 world = inputCamera.ScreenToWorldPoint(new Vector3(screen.x, screen.y, depth));
        return world;
    }

    public void SetBody(SquishyRubberBody value)
    {
        body = value;
    }
}
