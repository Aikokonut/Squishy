using UnityEngine;

/// <summary>
/// Press-first input for squishy feel. Drag only after a strong swipe,
/// and pulls nearby points with falloff to reduce mesh folding.
/// </summary>
public class SquishyFingerDrag : MonoBehaviour
{
	[SerializeField] SquishySoftBody body;

	[Header("Press")]
	[SerializeField] float pressRadius = 0.55f;
	[SerializeField] float pressStrength = 0.55f;
	[SerializeField] float pressStrengthMax = 1.6f;
	[SerializeField] float chargeTime = 0.7f;
	[SerializeField] float hitPadding = 0.35f;

	[Header("Drag (only after swipe)")]
	[SerializeField] bool enableDrag = false;
	[SerializeField] float swipeToDragDistance = 2.5f;
	[SerializeField] float grabRadius = 0.4f;
	[SerializeField] float dragFrequency = 1.5f;
	[SerializeField] float dragDamping = 0.9f;
	[SerializeField] float fingerSmooth = 0.1f;
	[SerializeField] int neighborCount = 2;
	[SerializeField] float neighborFrequencyScale = 0.45f;
	[SerializeField] bool drawDebugLines = false;

	[Header("Two Finger Stretch")]
	[SerializeField, Min(0f)] float twoFingerStretchStrength = 12f;

	[Header("General")]
	[SerializeField] int maxFingers = 5;

	enum Mode
	{
		None,
		Press,
		Drag,
		Stretch
	}

	class FingerGrab
	{
		public bool active;
		public int fingerId;
		public int slot;
		public Mode mode;
		public float holdTime;
		public Vector2 startPos;
		public Vector2 currentPos;
		public Vector2 lastPos;
		public Vector2 fingerVel;
		public Vector2 smoothPos;
		public Vector2 smoothVel;
		public Vector2 stretchStartPos;
		public Rigidbody2D fingerRb;
		public SpringJoint2D[] joints;
		public LineRenderer line;
	}

	FingerGrab[] grabs;
	Camera cam;
	bool mouseHeld;
	const int MouseId = -100;
	const int MaxJointsPerFinger = 5;

	void Awake()
	{
		if (body == null)
			body = GetComponent<SquishySoftBody>();

		cam = Camera.main;
		grabs = new FingerGrab[maxFingers];

		for (int i = 0; i < maxFingers; i++)
		{
			GameObject go = new GameObject("Finger_" + i);
			go.transform.SetParent(transform, false);

			Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
			rb.bodyType = RigidbodyType2D.Kinematic;
			rb.interpolation = RigidbodyInterpolation2D.Interpolate;

			SpringJoint2D[] joints = new SpringJoint2D[MaxJointsPerFinger];
			for (int j = 0; j < MaxJointsPerFinger; j++)
			{
				SpringJoint2D joint = go.AddComponent<SpringJoint2D>();
				joint.enabled = false;
				joint.autoConfigureDistance = false;
				joint.distance = 0.01f;
				joint.frequency = dragFrequency;
				joint.dampingRatio = dragDamping;
				joint.enableCollision = false;
				joints[j] = joint;
			}

			LineRenderer lr = go.AddComponent<LineRenderer>();
			lr.enabled = false;
			lr.positionCount = 2;
			lr.widthMultiplier = 0.04f;
			Shader shader = Shader.Find("Sprites/Default");
			if (shader == null)
				shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
			lr.material = new Material(shader);
			lr.startColor = new Color(1f, 1f, 1f, 0.55f);
			lr.endColor = new Color(1f, 1f, 1f, 0.1f);
			lr.sortingOrder = 10;

			grabs[i] = new FingerGrab
			{
				fingerRb = rb,
				joints = joints,
				line = lr,
				fingerId = int.MinValue,
				slot = i,
				mode = Mode.None
			};
		}
	}

	void Update()
	{
		if (body == null || !body.IsBuilt)
			return;

		if (cam == null)
			cam = Camera.main;
		if (cam == null)
			return;

		if (Input.touchCount > 0)
			HandleTouches();
		else
			HandleMouse();

		for (int i = 0; i < grabs.Length; i++)
		{
			FingerGrab g = grabs[i];
			if (!g.active || g.mode != Mode.Press)
				continue;

			g.holdTime += Time.deltaTime;
			float t = chargeTime > 0.01f ? Mathf.Clamp01(g.holdTime / chargeTime) : 1f;
			float strength = Mathf.Lerp(pressStrength, pressStrengthMax, t);
			float radius = pressRadius * Mathf.Lerp(1f, 1.55f, t);
			body.SetPress(g.slot, g.currentPos, strength, radius);
			g.line.enabled = false;
		}
	}

	void FixedUpdate()
	{
		if (body == null || !body.IsBuilt)
			return;

		FingerGrab stretchA = null;
		FingerGrab stretchB = null;
		for (int i = 0; i < grabs.Length; i++)
		{
			if (!grabs[i].active || grabs[i].mode != Mode.Stretch) continue;
			if (stretchA == null) stretchA = grabs[i];
			else { stretchB = grabs[i]; break; }
		}
		if (stretchA != null && stretchB != null)
			body.ApplyTwoFingerStretch(stretchA.stretchStartPos, stretchB.stretchStartPos,
				stretchA.currentPos, stretchB.currentPos, twoFingerStretchStrength);

		for (int i = 0; i < grabs.Length; i++)
		{
			FingerGrab g = grabs[i];
			if (!g.active)
				continue;

			if (g.mode == Mode.Stretch)
				continue;

			if (g.mode == Mode.Press)
			{
				body.ApplyShearForce(g.currentPos, g.fingerVel, pressRadius, pressStrength);
				continue;
			}

			if (g.mode != Mode.Drag)
				continue;

			g.fingerRb.MovePosition(g.smoothPos);

			if (drawDebugLines && g.joints[0].connectedBody != null)
			{
				g.line.enabled = true;
				g.line.SetPosition(0, g.smoothPos);
				g.line.SetPosition(1, g.joints[0].connectedBody.position);
			}
		}
	}

	void HandleTouches()
	{
		for (int t = 0; t < Input.touchCount; t++)
		{
			Touch touch = Input.GetTouch(t);
			Vector2 world = ScreenToWorld(touch.position);

			if (touch.phase == TouchPhase.Began)
				BeginFinger(touch.fingerId, world);
			else if (touch.phase == TouchPhase.Moved || touch.phase == TouchPhase.Stationary)
				MoveFinger(touch.fingerId, world);
			else if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled)
				EndFinger(touch.fingerId);
		}
	}

	void HandleMouse()
	{
		Vector2 world = ScreenToWorld(Input.mousePosition);

		if (Input.GetMouseButtonDown(0))
		{
			BeginFinger(MouseId, world);
			mouseHeld = true;
		}
		else if (mouseHeld && Input.GetMouseButton(0))
		{
			MoveFinger(MouseId, world);
		}
		else if (mouseHeld && Input.GetMouseButtonUp(0))
		{
			EndFinger(MouseId);
			mouseHeld = false;
		}
	}

	void BeginFinger(int fingerId, Vector2 worldPos)
	{
		if (FindGrab(fingerId) != null)
			return;

		bool inside = body.ContainsWorldPoint(worldPos);
		bool near = body.IsNearBody(worldPos, hitPadding);
		// #region agent log
		Vector2 center = body.GetCenter();
		float distCenter = Vector2.Distance(worldPos, center);
		SquishyAgentDebug.Log("A", "SquishyFingerDrag.BeginFinger", "press begin hit-test",
			"{\"inside\":" + (inside ? "true" : "false") +
			",\"near\":" + (near ? "true" : "false") +
			",\"distCenter\":" + distCenter.ToString("F3") +
			",\"pressRadius\":" + pressRadius.ToString("F3") +
			",\"bodyRadius\":" + body.Radius.ToString("F3") + "}");
		// #endregion
		if (!inside && !near)
			return;

		FingerGrab slot = FindFreeGrab();
		if (slot == null)
			return;

		slot.active = true;
		slot.fingerId = fingerId;
		slot.mode = Mode.Press;
		slot.holdTime = 0f;
		slot.startPos = worldPos;
		slot.currentPos = worldPos;
		slot.lastPos = worldPos;
		slot.fingerVel = Vector2.zero;
		slot.smoothPos = worldPos;
		slot.smoothVel = Vector2.zero;
		slot.fingerRb.position = worldPos;
		DisableJoints(slot);
		slot.line.enabled = false;

		body.ApplyDentImpulse(worldPos, pressStrength, pressRadius);

		FingerGrab first = null;
		for (int i = 0; i < grabs.Length; i++)
		{
			FingerGrab candidate = grabs[i];
			if (candidate == slot || !candidate.active) continue;
			if (candidate.mode == Mode.Drag) continue;
			first = candidate;
			break;
		}
		if (first != null)
		{
			body.ClearPress(first.slot);
			body.ClearPress(slot.slot);
			DisableJoints(first);
			DisableJoints(slot);
			first.mode = Mode.Stretch;
			slot.mode = Mode.Stretch;
			first.stretchStartPos = first.currentPos;
			slot.stretchStartPos = slot.currentPos;
			first.smoothVel = slot.smoothVel = Vector2.zero;
			body.SetTwoFingerStretch(true);
		}
	}

	void MoveFinger(int fingerId, Vector2 worldPos)
	{
		FingerGrab g = FindGrab(fingerId);
		if (g == null)
			return;

		float dt = Mathf.Max(Time.deltaTime, 0.0001f);
		g.fingerVel = (worldPos - g.lastPos) / dt;
		g.lastPos = worldPos;
		g.currentPos = worldPos;

		if (g.mode == Mode.Stretch)
			return;

		if (g.mode == Mode.Press)
		{
			if (enableDrag)
			{
				float swipe = Vector2.Distance(g.startPos, worldPos);
				if (swipe >= swipeToDragDistance)
					SwitchToDrag(g, worldPos);
			}
		}
		else if (g.mode == Mode.Drag)
		{
			g.smoothPos = Vector2.SmoothDamp(g.smoothPos, worldPos, ref g.smoothVel, fingerSmooth, 25f, Time.deltaTime);
		}
	}

	void SwitchToDrag(FingerGrab g, Vector2 worldPos)
	{
		int index;
		Rigidbody2D point = body.FindNearestPoint(worldPos, grabRadius, out index);
		if (point == null)
			point = body.FindNearestPoint(g.startPos, grabRadius * 1.5f, out index);
		if (point == null)
			point = body.FindNearestPointAny(worldPos, out index);
		if (point == null || index < 0)
			return;

		body.ClearPress(g.slot);
		g.mode = Mode.Drag;
		g.smoothPos = worldPos;
		g.smoothVel = Vector2.zero;
		g.fingerRb.position = worldPos;

		DisableJoints(g);

		int jointUsed = 0;
		AttachJoint(g, jointUsed++, point, worldPos, dragFrequency);

		int count = body.PointCount;
		int neighbors = Mathf.Clamp(neighborCount, 0, 2);
		for (int n = 1; n <= neighbors; n++)
		{
			float freq = dragFrequency * neighborFrequencyScale / n;

			int left = (index - n + count) % count;
			int right = (index + n) % count;

			if (jointUsed < g.joints.Length)
				AttachJoint(g, jointUsed++, body.GetPoint(left), worldPos, freq);
			if (jointUsed < g.joints.Length)
				AttachJoint(g, jointUsed++, body.GetPoint(right), worldPos, freq);
		}
	}

	void AttachJoint(FingerGrab g, int jointIndex, Rigidbody2D point, Vector2 worldPos, float frequency)
	{
		if (point == null || jointIndex < 0 || jointIndex >= g.joints.Length)
			return;

		SpringJoint2D joint = g.joints[jointIndex];
		joint.connectedBody = point;
		joint.anchor = Vector2.zero;
		joint.connectedAnchor = point.transform.InverseTransformPoint(worldPos);
		joint.distance = 0.02f * (1f + jointIndex * 0.35f);
		joint.frequency = frequency;
		joint.dampingRatio = dragDamping;
		joint.enabled = true;
	}

	void DisableJoints(FingerGrab g)
	{
		for (int i = 0; i < g.joints.Length; i++)
		{
			g.joints[i].connectedBody = null;
			g.joints[i].enabled = false;
		}
	}

	void EndFinger(int fingerId)
	{
		FingerGrab g = FindGrab(fingerId);
		if (g == null)
			return;

		bool wasStretch = g.mode == Mode.Stretch;
		body.ClearPress(g.slot);
		g.active = false;
		g.fingerId = int.MinValue;
		g.mode = Mode.None;
		DisableJoints(g);
		g.line.enabled = false;
		g.smoothVel = Vector2.zero;
		if (wasStretch)
		{
			body.SetTwoFingerStretch(false);
			for (int i = 0; i < grabs.Length; i++)
			{
				FingerGrab remaining = grabs[i];
				if (!remaining.active || remaining.mode != Mode.Stretch) continue;
				remaining.mode = Mode.Press;
				remaining.startPos = remaining.currentPos;
				remaining.lastPos = remaining.currentPos;
				remaining.fingerVel = Vector2.zero;
				remaining.holdTime = 0f;
			}
		}
	}

	FingerGrab FindGrab(int fingerId)
	{
		for (int i = 0; i < grabs.Length; i++)
		{
			if (grabs[i].active && grabs[i].fingerId == fingerId)
				return grabs[i];
		}
		return null;
	}

	FingerGrab FindFreeGrab()
	{
		for (int i = 0; i < grabs.Length; i++)
		{
			if (!grabs[i].active)
				return grabs[i];
		}
		return null;
	}

	Vector2 ScreenToWorld(Vector2 screen)
	{
		Vector3 w = cam.ScreenToWorldPoint(new Vector3(screen.x, screen.y, -cam.transform.position.z));
		return w;
	}

	public void SetBody(SquishySoftBody softBody)
	{
		body = softBody;
	}
}
