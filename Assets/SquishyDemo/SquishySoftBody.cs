using System.Collections.Generic;
using UnityEngine;

public class SquishySoftBody : MonoBehaviour
{
	public enum SquishyProfile { Squishy, Slime }

	[Header("Profile")]
	[SerializeField] SquishyProfile profile = SquishyProfile.Squishy;

	[Header("Shape")]
	[SerializeField] int pointCount = 24;
	[SerializeField] float radius = 1.2f;
	[SerializeField] bool useSpritePhysicsShape = false;
	[SerializeField] bool useRuntimeAlphaShape = true;
	[SerializeField, Range(0.01f, 0.99f)] float alphaThreshold = 0.2f;
	[SerializeField] int alphaScanStep = 1;
	[SerializeField] float pointRadius = 0.06f;
	[SerializeField] float pointMass = 1f;
	[SerializeField] float linearDrag = 5f;
	[SerializeField] float angularDrag = 0.8f;

	[Header("Springs")]
	[SerializeField] float edgeFrequency = 16f;
	[SerializeField] float edgeDamping = 0.95f;
	[SerializeField] float crossFrequency = 10f;
	[SerializeField] float crossDamping = 0.55f;
	[SerializeField] bool connectSkipOne = true;
	[SerializeField] bool connectDiameter = true;

	[Header("Stretch / shape")]
	[SerializeField] bool stretchStiffen = true;
	[SerializeField] float stretchChangeMax = 0.4f;
	[SerializeField] float maxEdgeFrequency = 18f;
	[SerializeField] float shapeSpringK = 32f;
	[SerializeField] float shapeDamp = 18f;
	[SerializeField] float pressure = 0.5f;
	[SerializeField] float areaConstraintStrength = 8f;
	[SerializeField] float pressedShapeMul = 0.45f;
	[SerializeField] float releaseShapeMul = 1f;

	[Header("Squish")]
	[SerializeField] float squishCompress = 0.25f;
	[SerializeField] float squishBulge = 0f;
	[SerializeField] float squishFollow = 22f;
	[SerializeField] float maxSquish = 0.25f;
	[SerializeField] float rimPull = 1.05f;
	[SerializeField] float releaseDelay = 0.02f;
	[SerializeField] float recoverySpeed = 15f;
	[SerializeField] float surfaceTensionK = 3f;
	[SerializeField] float densifyMax = 2f;
	[SerializeField] float shearK = 5f;
	[SerializeField] int clayInteriorRings = 3;

	[Header("Limits")]
	[SerializeField] float minRadiusFactor = 0.5f;
	[SerializeField] float maxRadiusFactor = 1.55f;
	[SerializeField] float maxEdgeStretch = 1.15f;
	[SerializeField] float minEdgeFactor = 0.7f;
	[SerializeField] float pressRadius = 0.55f;

	[Header("Visual")]
	[SerializeField] Sprite sourceSprite;
	[SerializeField] Color fillColor = Color.white;
	[SerializeField] Color outlineColor = new Color(0.85f, 0.25f, 0.45f, 0.65f);
	[SerializeField] float outlineWidth = 0.045f;
	[SerializeField] bool showOutline = true;
	[SerializeField] Vector2 uvOffset = Vector2.zero;
	[SerializeField] Vector2 uvScale = Vector2.one;

	Rigidbody2D[] points;
	Vector2[] restOffsets, initialRestOffsets, restUvs;
	float[] restRadii, edgeRestLengths;
	SpringJoint2D[] edgeJoints;
	LineRenderer outline;
	MeshFilter meshFilter;
	MeshRenderer meshRenderer;
	Mesh mesh;
	Vector3[] meshVerts, outlineBuf;
	Vector2[] meshUv, clayRest, clayOffset, clayTarget;
	int[] meshTris;
	Material fillMat;
	float[] clayRingScale;
	bool built, claySettled = true;
	float restArea, initialRestArea, restPerimeter, releaseTimer, shapeScale = 1f;
	int pressActiveCount, clayVertCount, clayRingCount, clayCenterIndex;
	bool twoFingerStretchActive;
	Vector2 shapeCenterLocal, cachedCenter;
	float cachedCos = 1f, cachedSin;

	struct PressSample { public bool active; public Vector2 worldPos; public float strength, radius; }
	PressSample[] activePresses = new PressSample[8];

	public Rigidbody2D[] Points { get { return points; } }
	public bool IsBuilt { get { return built; } }
	public float Radius { get { return radius; } }
	public int PointCount { get { return built ? pointCount : 0; } }

	public void ConfigureForDemo(int n, float r, float shapeK, float p, float edgeFreq)
	{
		pointCount = n; radius = r; pressure = p; ApplyProfile();
	}

	public void ConfigureShapeSource(bool phys, bool alpha, float thresh, int step)
	{
		useSpritePhysicsShape = phys;
		useRuntimeAlphaShape = alpha;
		alphaThreshold = Mathf.Clamp(thresh, 0.01f, 0.99f);
		alphaScanStep = Mathf.Max(1, step);
	}

	public void SetSprite(Sprite s) { sourceSprite = s; if (built) ApplySpriteToMaterial(); }
	void Start() { ApplyProfile(); if (!built) Build(); }
	void OnValidate() { ApplyProfile(); }
	void OnDestroy() { if (mesh) Destroy(mesh); if (fillMat) Destroy(fillMat); }

	void ApplyProfile()
	{
		if (profile == SquishyProfile.Squishy)
		{
			shapeSpringK = 32f; shapeDamp = 18f; edgeFrequency = 16f; edgeDamping = 0.95f;
			areaConstraintStrength = 8f; squishCompress = 0.25f; maxSquish = 0.25f;
			releaseDelay = 0.02f; recoverySpeed = 15f; maxEdgeStretch = 1.15f; minEdgeFactor = 0.7f;
			releaseShapeMul = 1f; pressedShapeMul = 0.45f;
		}
		else
		{
			shapeSpringK = 18f; shapeDamp = 5f; edgeFrequency = 7f; edgeDamping = 0.75f;
			areaConstraintStrength = 4f; squishCompress = 0.55f; maxSquish = 0.65f;
			releaseDelay = 0.15f; recoverySpeed = 3f; maxEdgeStretch = 1.5f; minEdgeFactor = 0.4f;
			releaseShapeMul = 0.85f; pressedShapeMul = 0.4f;
		}
		if (!built || edgeJoints == null) return;
		for (int i = 0; i < edgeJoints.Length; i++)
		{
			if (edgeJoints[i] == null) continue;
			edgeJoints[i].frequency = edgeFrequency;
			edgeJoints[i].dampingRatio = edgeDamping;
		}
	}

	[ContextMenu("Rebuild")]
	public void Build()
	{
		ClearChildren();
		ApplyProfile();
		pointCount = Mathf.Clamp(pointCount, 8, 64);
		List<Vector2> shape = BuildLocalShape();
		if (shape == null || shape.Count < 3) shape = BuildCircleShape();
		pointCount = Mathf.Clamp(shape.Count, 3, 64);

		points = new Rigidbody2D[pointCount];
		restOffsets = new Vector2[pointCount];
		restRadii = new float[pointCount];
		edgeRestLengths = new float[pointCount];
		edgeJoints = new SpringJoint2D[pointCount];

		Vector2 c = Vector2.zero;
		for (int i = 0; i < pointCount; i++) c += shape[i];
		c /= pointCount;
		if (c.sqrMagnitude > 1e-7f)
		{
			for (int i = 0; i < pointCount; i++) shape[i] -= c;
			shapeCenterLocal += c / (Mathf.Abs(shapeScale) > 1e-4f ? shapeScale : 1f);
		}

		var cols = new CircleCollider2D[pointCount];
		int layer = gameObject.layer;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 local = shape[i];
			restOffsets[i] = local;
			restRadii[i] = local.magnitude;
			var go = new GameObject("Point_" + i);
			go.transform.SetParent(transform, false);
			go.transform.localPosition = local;
			go.layer = layer;
			var rb = go.AddComponent<Rigidbody2D>();
			rb.mass = pointMass; rb.gravityScale = 0f;
			rb.linearDamping = linearDrag; rb.angularDamping = angularDrag;
			rb.collisionDetectionMode = CollisionDetectionMode2D.Discrete;
			rb.interpolation = RigidbodyInterpolation2D.None;
			rb.constraints = RigidbodyConstraints2D.FreezeRotation;
			cols[i] = go.AddComponent<CircleCollider2D>();
			cols[i].radius = pointRadius;
			points[i] = rb;
		}
		for (int i = 0; i < pointCount; i++)
			for (int j = i + 1; j < pointCount; j++)
				Physics2D.IgnoreCollision(cols[i], cols[j], true);

		BuildSprings();
		BuildVisual();
		restArea = initialRestArea = ComputeArea();
		restPerimeter = ComputePerimeter();
		RefreshEdgeRest();
		initialRestOffsets = (Vector2[])restOffsets.Clone();
		radius = Avg(restRadii);
		releaseTimer = 0f; claySettled = true; built = true;
		CacheBody();
	}

	List<Vector2> BuildLocalShape()
	{
		restUvs = null;
		if (pointCount > 20) alphaScanStep = 1;
		if (sourceSprite == null) return BuildCircleShape();

		if (useSpritePhysicsShape)
		{
			List<Vector2> best = null;
			for (int i = 0; i < sourceSprite.GetPhysicsShapeCount(); i++)
			{
				var s = new List<Vector2>();
				sourceSprite.GetPhysicsShape(i, s);
				if (s.Count < 3) continue;
				if (best == null || Mathf.Abs(SignedArea(s)) > Mathf.Abs(SignedArea(best))) best = s;
			}
			if (best != null)
			{
				EnsureCCW(best);
				var fitted = FitShape(best);
				restUvs = BuildUvs(fitted);
				return Resample(fitted, Mathf.Clamp(pointCount, 8, 40));
			}
		}

		if (useRuntimeAlphaShape)
		{
			List<Vector2> poly, uvs;
			if (TryAlphaShape(out poly, out uvs))
			{
				SmoothPoly(poly, uvs);
				var fitted = FitShape(poly);
				var resampled = Resample(fitted, Mathf.Clamp(pointCount, 8, 48));
				restUvs = ResampleUvs(fitted, uvs, resampled);
				return resampled;
			}
		}
		return BuildCircleShape();
	}

	bool TryAlphaShape(out List<Vector2> local, out List<Vector2> uvs)
	{
		local = null; uvs = null;
		if (sourceSprite == null || sourceSprite.texture == null || !sourceSprite.texture.isReadable) return false;
		Texture2D tex = sourceSprite.texture;
		Rect tr = sourceSprite.textureRect;
		int x0 = Mathf.FloorToInt(tr.xMin), y0 = Mathf.FloorToInt(tr.yMin);
		int x1 = Mathf.CeilToInt(tr.xMax) - 1, y1 = Mathf.CeilToInt(tr.yMax) - 1;
		int step = Mathf.Max(1, alphaScanStep);
		Color32[] px = tex.GetPixels32();
		int w = tex.width, h = tex.height;

		int sx = -1, sy = -1;
		for (int y = y0; y <= y1 && sx < 0; y += step)
			for (int x = x0; x <= x1; x += step)
				if (Solid(px, w, h, x, y) && !Solid(px, w, h, x - step, y)) { sx = x; sy = y; break; }
		if (sx < 0) return false;

		var contour = Trace(px, w, h, sx, sy, x0, y0, x1, y1, step);
		if (contour == null || contour.Count < 8) return false;

		local = new List<Vector2>(contour.Count);
		uvs = new List<Vector2>(contour.Count);
		float ppu = sourceSprite.pixelsPerUnit;
		Vector2 pivot = sourceSprite.pivot;
		float iw = 1f / w, ih = 1f / h;
		for (int i = 0; i < contour.Count; i++)
		{
			int x = contour[i].x, y = contour[i].y;
			local.Add(new Vector2((x - tr.x - pivot.x) / ppu, (y - tr.y - pivot.y) / ppu));
			uvs.Add(new Vector2((x + 0.5f) * iw, (y + 0.5f) * ih));
		}
		if (SignedArea(local) < 0f) { local.Reverse(); uvs.Reverse(); }
		return true;
	}

	List<Vector2Int> Trace(Color32[] px, int tw, int th, int sx, int sy, int minX, int minY, int maxX, int maxY, int step)
	{
		int[] dx = { step, step, 0, -step, -step, -step, 0, step };
		int[] dy = { 0, -step, -step, -step, 0, step, step, step };
		var c = new List<Vector2Int>(256);
		int x = sx, y = sy, dir = 0, guard = 0;
		do
		{
			c.Add(new Vector2Int(x, y));
			bool moved = false;
			int start = (dir + 6) % 8;
			for (int i = 0; i < 8; i++)
			{
				int nd = (start + i) % 8, nx = x + dx[nd], ny = y + dy[nd];
				if (nx < minX || ny < minY || nx > maxX || ny > maxY) continue;
				if (!Solid(px, tw, th, nx, ny)) continue;
				x = nx; y = ny; dir = nd; moved = true; break;
			}
			if (!moved || ++guard > 8192) break;
			if (x == sx && y == sy && c.Count >= 8) break;
		} while (true);
		if (c.Count > 2 && c[0] == c[c.Count - 1]) c.RemoveAt(c.Count - 1);
		return c.Count >= 8 ? c : null;
	}

	bool Solid(Color32[] px, int w, int h, int x, int y)
	{
		if ((uint)x >= (uint)w || (uint)y >= (uint)h) return false;
		return px[y * w + x].a >= alphaThreshold * 255f;
	}

	List<Vector2> BuildCircleShape()
	{
		var s = new List<Vector2>(pointCount);
		restUvs = new Vector2[pointCount];
		for (int i = 0; i < pointCount; i++)
		{
			float a = (Mathf.PI * 2f * i) / pointCount;
			s.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius);
			restUvs[i] = new Vector2(0.5f + Mathf.Cos(a) * 0.5f, 0.5f + Mathf.Sin(a) * 0.5f);
		}
		shapeCenterLocal = Vector2.zero; shapeScale = 1f;
		return s;
	}

	List<Vector2> FitShape(List<Vector2> shape)
	{
		Vector2 min = shape[0], max = shape[0];
		for (int i = 1; i < shape.Count; i++) { min = Vector2.Min(min, shape[i]); max = Vector2.Max(max, shape[i]); }
		shapeCenterLocal = (min + max) * 0.5f;
		float maxDim = Mathf.Max(max.x - min.x, max.y - min.y);
		if (maxDim < 1e-4f) maxDim = 1f;
		shapeScale = (radius * 2f) / maxDim;
		var r = new List<Vector2>(shape.Count);
		for (int i = 0; i < shape.Count; i++) r.Add((shape[i] - shapeCenterLocal) * shapeScale);
		EnsureCCW(r);
		return r;
	}

	void SmoothPoly(List<Vector2> shape, List<Vector2> uvs)
	{
		if (shape == null || shape.Count < 6) return;
		int n = shape.Count;
		var buf = new Vector2[n];
		var ubuf = uvs != null && uvs.Count == n ? new Vector2[n] : null;
		for (int i = 0; i < n; i++)
		{
			buf[i] = (shape[(i - 1 + n) % n] + shape[i] * 2f + shape[(i + 1) % n]) * 0.25f;
			if (ubuf != null) ubuf[i] = (uvs[(i - 1 + n) % n] + uvs[i] * 2f + uvs[(i + 1) % n]) * 0.25f;
		}
		for (int i = 0; i < n; i++) { shape[i] = buf[i]; if (ubuf != null) uvs[i] = ubuf[i]; }
	}

	Vector2[] BuildUvs(List<Vector2> local)
	{
		var uvs = new Vector2[local.Count];
		if (sourceSprite == null || sourceSprite.texture == null)
		{
			for (int i = 0; i < uvs.Length; i++) uvs[i] = new Vector2(0.5f, 0.5f);
			return uvs;
		}
		for (int i = 0; i < local.Count; i++) uvs[i] = UvFromLocal(local[i]);
		return uvs;
	}

	Vector2[] ResampleUvs(List<Vector2> src, IList<Vector2> srcUv, List<Vector2> dst)
	{
		var r = new Vector2[dst.Count];
		if (src == null || srcUv == null || src.Count == 0)
		{
			for (int i = 0; i < r.Length; i++) r[i] = new Vector2(0.5f, 0.5f);
			return r;
		}
		float sp = 0f; var sc = new float[src.Count + 1];
		for (int i = 0; i < src.Count; i++) { sc[i] = sp; sp += Vector2.Distance(src[i], src[(i + 1) % src.Count]); }
		sc[src.Count] = sp;
		if (sp < 1e-4f) { for (int i = 0; i < r.Length; i++) r[i] = srcUv[0]; return r; }
		float dp = 0f; var dc = new float[dst.Count];
		for (int i = 0; i < dst.Count; i++) { dc[i] = dp; dp += Vector2.Distance(dst[i], dst[(i + 1) % dst.Count]); }
		for (int i = 0; i < dst.Count; i++)
		{
			float t = (dc[i] / Mathf.Max(dp, 1e-4f)) * sp;
			int seg = 0; while (seg < src.Count - 1 && sc[seg + 1] < t) seg++;
			float lt = Mathf.Clamp01((t - sc[seg]) / Mathf.Max(1e-4f, sc[seg + 1] - sc[seg]));
			r[i] = Vector2.Lerp(srcUv[seg % srcUv.Count], srcUv[(seg + 1) % srcUv.Count], lt);
		}
		return r;
	}

	List<Vector2> Resample(List<Vector2> shape, int target)
	{
		target = Mathf.Clamp(target, 8, 64);
		if (shape.Count <= target) { var copy = new List<Vector2>(shape); EnsureCCW(copy); return copy; }
		float peri = 0f;
		for (int i = 0; i < shape.Count; i++) peri += Vector2.Distance(shape[i], shape[(i + 1) % shape.Count]);
		if (peri < 1e-4f) return shape;
		float step = peri / target, acc = 0f, next = step;
		var sampled = new List<Vector2>(target) { shape[0] };
		for (int i = 0; i < shape.Count; i++)
		{
			Vector2 a = shape[i], b = shape[(i + 1) % shape.Count];
			float seg = Vector2.Distance(a, b);
			while (acc + seg >= next && sampled.Count < target)
			{
				Vector2 p = Vector2.Lerp(a, b, (next - acc) / seg);
				if (Vector2.Distance(p, sampled[sampled.Count - 1]) < 0.01f) { next += step * 0.5f; continue; }
				sampled.Add(p); next += step;
			}
			acc += seg;
		}
		EnsureCCW(sampled);
		return sampled;
	}

	void BuildSprings()
	{
		for (int i = 0; i < pointCount; i++)
		{
			int n = (i + 1) % pointCount;
			var j = points[i].gameObject.AddComponent<SpringJoint2D>();
			j.connectedBody = points[n]; j.autoConfigureDistance = false; j.enableCollision = false;
			j.distance = Mathf.Max(0.05f, Vector2.Distance(points[i].position, points[n].position));
			j.frequency = edgeFrequency; j.dampingRatio = edgeDamping;
			edgeJoints[i] = j; edgeRestLengths[i] = j.distance;
		}
		if (connectSkipOne)
			for (int i = 0; i < pointCount; i++)
			{
				int n = (i + 2) % pointCount; if (n <= i) continue;
				var j = points[i].gameObject.AddComponent<SpringJoint2D>();
				j.connectedBody = points[n]; j.autoConfigureDistance = false; j.enableCollision = false;
				j.distance = Vector2.Distance(points[i].position, points[n].position);
				j.frequency = crossFrequency; j.dampingRatio = crossDamping;
			}
		if (connectDiameter && pointCount >= 8)
		{
			int half = pointCount / 2;
			for (int i = 0; i < half; i++)
			{
				var j = points[i].gameObject.AddComponent<SpringJoint2D>();
				j.connectedBody = points[i + half]; j.autoConfigureDistance = false; j.enableCollision = false;
				j.distance = Vector2.Distance(points[i].position, points[i + half].position);
				j.frequency = crossFrequency * 0.9f; j.dampingRatio = crossDamping;
			}
		}
	}

	void BuildVisual()
	{
		var og = new GameObject("Outline");
		og.transform.SetParent(transform, false);
		outline = og.AddComponent<LineRenderer>();
		outline.useWorldSpace = true; outline.loop = true;
		outline.widthMultiplier = outlineWidth; outline.positionCount = pointCount;
		outline.material = MakeMat(outlineColor, null);
		outline.startColor = outline.endColor = outlineColor;
		outline.sortingOrder = 2; outline.numCornerVertices = outline.numCapVertices = 0;
		outline.enabled = showOutline;
		outlineBuf = new Vector3[pointCount];

		var fg = new GameObject("Fill");
		fg.transform.SetParent(transform, false);
		meshFilter = fg.AddComponent<MeshFilter>();
		meshRenderer = fg.AddComponent<MeshRenderer>();
		fillMat = MakeMat(fillColor, null);
		meshRenderer.sharedMaterial = fillMat; meshRenderer.sortingOrder = 1;
		mesh = new Mesh { name = "SquishyFill" }; mesh.MarkDynamic();
		meshFilter.sharedMesh = mesh;
		BuildClay(); ApplySpriteToMaterial();
	}

	void BuildClay()
	{
		clayRingCount = Mathf.Clamp(clayInteriorRings, 2, 6) + 1;
		clayRingScale = new float[clayRingCount];
		clayRingScale[0] = 1f;
		for (int r = 1; r < clayRingCount; r++)
			clayRingScale[r] = r == 1 ? 0.93f : 1f - ((r - 1) / (float)(clayRingCount - 1));
		clayVertCount = pointCount * clayRingCount + 1;
		clayCenterIndex = clayVertCount - 1;
		clayRest = new Vector2[clayVertCount]; clayOffset = new Vector2[clayVertCount]; clayTarget = new Vector2[clayVertCount];
		meshVerts = new Vector3[clayVertCount]; meshUv = new Vector2[clayVertCount];
		for (int r = 0; r < clayRingCount; r++)
			for (int i = 0; i < pointCount; i++)
			{
				int idx = r * pointCount + i;
				clayRest[idx] = restOffsets[i] * clayRingScale[r];
				meshUv[idx] = UvFromLocal(clayRest[idx]);
			}
		clayRest[clayCenterIndex] = Vector2.zero;
		meshUv[clayCenterIndex] = UvFromLocal(Vector2.zero);
		meshTris = BuildTris();
	}

	Vector2 UvFromLocal(Vector2 local)
	{
		if (sourceSprite == null || sourceSprite.texture == null)
			return AdjustUv(new Vector2(0.5f, 0.5f));
		float scale = Mathf.Abs(shapeScale) > 1e-4f ? shapeScale : 1f;
		Texture2D tex = sourceSprite.texture; Rect tr = sourceSprite.textureRect;
		Vector2 u = local / scale + shapeCenterLocal;
		return AdjustUv(new Vector2(
			(u.x * sourceSprite.pixelsPerUnit + sourceSprite.pivot.x + tr.x) / tex.width,
			(u.y * sourceSprite.pixelsPerUnit + sourceSprite.pivot.y + tr.y) / tex.height));
	}

	Vector2 AdjustUv(Vector2 uv)
	{
		uv.x = (uv.x - 0.5f) * uvScale.x + 0.5f + uvOffset.x;
		uv.y = (uv.y - 0.5f) * uvScale.y + 0.5f + uvOffset.y;
		return uv;
	}

	int[] BuildTris()
	{
		var t = new int[pointCount * (clayRingCount - 1) * 6 + pointCount * 3];
		int w = 0;
		for (int r = 0; r < clayRingCount - 1; r++)
		{
			int a = r * pointCount, b = (r + 1) * pointCount;
			for (int i = 0; i < pointCount; i++)
			{
				int i1 = (i + 1) % pointCount;
				t[w++] = a + i; t[w++] = a + i1; t[w++] = b + i1;
				t[w++] = a + i; t[w++] = b + i1; t[w++] = b + i;
			}
		}
		int inner = (clayRingCount - 1) * pointCount;
		for (int i = 0; i < pointCount; i++)
		{
			t[w++] = inner + i; t[w++] = inner + (i + 1) % pointCount; t[w++] = clayCenterIndex;
		}
		return t;
	}

	void ApplySpriteToMaterial()
	{
		if (fillMat == null) return;
		fillMat.mainTexture = sourceSprite != null ? sourceSprite.texture : null;
		fillMat.color = fillColor;
		if (meshUv != null && clayRest != null)
			for (int i = 0; i < clayVertCount; i++) meshUv[i] = UvFromLocal(clayRest[i]);
		if (mesh != null && meshUv != null && meshTris != null)
		{
			mesh.vertices = meshVerts; mesh.uv = meshUv; mesh.triangles = meshTris;
			mesh.bounds = new Bounds(Vector3.zero, new Vector3(radius * 4f, radius * 4f, 0.1f));
		}
	}

	public void SetPress(int slot, Vector2 worldPos, float strength, float radiusOverride = -1f)
	{
		if (!built || (uint)slot >= (uint)activePresses.Length) return;
		if (strength <= 0.001f) { activePresses[slot].active = false; return; }
		claySettled = false;
		activePresses[slot].active = true;
		activePresses[slot].worldPos = worldPos;
		activePresses[slot].strength = strength;
		activePresses[slot].radius = radiusOverride > 0f ? radiusOverride : pressRadius;
	}

	public void ClearPress(int slot)
	{
		if ((uint)slot < (uint)activePresses.Length) activePresses[slot].active = false;
	}

	public void SetTwoFingerStretch(bool active)
	{
		twoFingerStretchActive = active;
		if (edgeJoints == null) return;
		for (int i = 0; i < edgeJoints.Length; i++)
		{
			if (edgeJoints[i] == null) continue;
			edgeJoints[i].frequency = active ? edgeFrequency * 0.25f : edgeFrequency;
		}
	}

	public void ApplyTwoFingerStretch(Vector2 startA, Vector2 startB, Vector2 currentA, Vector2 currentB, float strength)
	{
		if (!built || !twoFingerStretchActive) return;

		float influenceRadius = Mathf.Max(pressRadius * 2.5f, radius * 0.65f);
		float invRadiusSq = 1f / (influenceRadius * influenceRadius);
		Vector2 deltaA = Vector2.ClampMagnitude(currentA - startA, radius * 1.5f);
		Vector2 deltaB = Vector2.ClampMagnitude(currentB - startB, radius * 1.5f);
		float force = Mathf.Clamp(strength, 0f, 30f);

		for (int i = 0; i < pointCount; i++)
		{
			Vector2 pos = points[i].position;
			float da = (pos - startA).sqrMagnitude;
			float db = (pos - startB).sqrMagnitude;
			float wa = Mathf.Exp(-da * invRadiusSq * 2f);
			float wb = Mathf.Exp(-db * invRadiusSq * 2f);
			Vector2 displacement = deltaA * wa + deltaB * wb;
			float weight = Mathf.Clamp01(wa + wb);
			if (weight > 0.001f)
				points[i].AddForce(displacement * (force * weight), ForceMode2D.Force);
		}
	}

	void FixedUpdate()
	{
		if (!built) return;
		pressActiveCount = 0;
		for (int i = 0; i < activePresses.Length; i++) if (activePresses[i].active) pressActiveCount++;
		CacheBody();
		UpdateSquish();
		ShapeRestore();
		if (pressActiveCount > 0)
		{
			AreaConstraint(); Pressure(); SurfaceTension(); StretchStiffen(); EnforceTopology();
		}
		else if ((Time.frameCount & 1) == 0)
		{
			AreaConstraint(); EnforceTopology();
		}
	}

	void LateUpdate() { if (!built) return; CacheBody(); UpdateVisual(); }

	void CacheBody()
	{
		cachedCenter = GetCenter();
		float ang = BodyAngle(cachedCenter);
		cachedCos = Mathf.Cos(ang); cachedSin = Mathf.Sin(ang);
	}

	public void ApplyDentImpulse(Vector2 worldPos, float strength, float radiusOverride = -1f)
	{
		if (!built || clayOffset == null) return;
		claySettled = false; CacheBody();
		System.Array.Clear(clayTarget, 0, clayVertCount);
		Accumulate(new PressSample { active = true, worldPos = worldPos, strength = Mathf.Max(0.1f, strength), radius = radiusOverride > 0f ? radiusOverride : pressRadius });
		ClampVec(clayTarget, maxSquish);
		for (int i = 0; i < clayVertCount; i++) clayOffset[i] = Vector2.Lerp(clayOffset[i], clayTarget[i], 0.85f);
		ClampVec(clayOffset, maxSquish * 0.8f);
	}

	void UpdateSquish()
	{
		if (clayOffset == null) return;
		float dt = Time.fixedDeltaTime;
		if (pressActiveCount > 0)
		{
			claySettled = false; releaseTimer = 0f;
			System.Array.Clear(clayTarget, 0, clayVertCount);
			for (int p = 0; p < activePresses.Length; p++) if (activePresses[p].active) Accumulate(activePresses[p]);
			ClampVec(clayTarget, maxSquish);
			float rate = Mathf.Clamp01(squishFollow * dt);
			for (int i = 0; i < clayVertCount; i++) clayOffset[i] = Vector2.Lerp(clayOffset[i], clayTarget[i], rate);
			ClampVec(clayOffset, maxSquish * 0.8f);
		}
		else if (!claySettled)
		{
			releaseTimer += dt;
			if (releaseTimer < releaseDelay) return;
			float rate = Mathf.Clamp01(recoverySpeed * dt), maxSq = 0f;
			for (int i = 0; i < clayVertCount; i++)
			{
				clayOffset[i] = Vector2.Lerp(clayOffset[i], Vector2.zero, rate);
				if (clayOffset[i].sqrMagnitude > maxSq) maxSq = clayOffset[i].sqrMagnitude;
			}
			if (maxSq < 1e-6f) { System.Array.Clear(clayOffset, 0, clayVertCount); claySettled = true; }
		}
	}

	void Accumulate(PressSample s)
	{
		float cos = cachedCos, sin = -cachedSin;
		Vector2 pl = s.worldPos - cachedCenter;
		pl = new Vector2(pl.x * cos - pl.y * sin, pl.x * sin + pl.y * cos);
		float str = Mathf.Clamp(s.strength, 0.1f, 2f);
		float r = Mathf.Max(0.2f, s.radius);
		float rMid = r * (1.35f + 0.9f * str);
		float rMidSq = rMid * rMid;
		float invR = 1f / Mathf.Max(0.1f, radius);
		for (int i = 0; i < clayVertCount; i++)
		{
			Vector2 rest = clayRest[i], d = rest - pl;
			float dsq = d.sqrMagnitude; if (dsq > rMidSq) continue;
			float dist = Mathf.Sqrt(dsq);
			Vector2 radial = dsq < 1e-6f ? (rest.sqrMagnitude > 1e-6f ? rest.normalized : Vector2.right) : d * (1f / dist);
			Vector2 target;
			if (dist <= r)
			{
				float t = 1f - dist / r, w = t * t * (3f - 2f * t);
				target = (-radial) * (squishCompress * w * str * maxSquish);
				if (squishBulge > 0.001f && t < 0.55f)
					target += radial * (squishBulge * 4f * w * (1f - w) * (1f - t / 0.55f) * str * maxSquish);
			}
			else target = -radial * (rimPull * Mathf.Sin(((dist - r) / Mathf.Max(0.001f, rMid - r)) * Mathf.PI) * str * maxSquish);
			// Center dents fully; stronger press also pulls rim inward.
			float depth = Mathf.Clamp01(rest.magnitude * invR);
			clayTarget[i] += target * Mathf.Lerp(1f, 0.45f + 0.55f * str, depth);
		}

		// Pull physics rim toward press — stronger hold = stronger rim suck-in.
		float pullR = rMid * 1.15f;
		float pullForce = 18f * str;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 delta = s.worldPos - points[i].position;
			float dist = delta.magnitude;
			if (dist > pullR || dist < 0.0001f) continue;
			float w = 1f - dist / pullR;
			points[i].AddForce(delta * ((pullForce * w * w) / dist), ForceMode2D.Force);
		}
	}

	static void ClampVec(Vector2[] a, float max)
	{
		float maxSq = max * max;
		for (int i = 0; i < a.Length; i++)
			if (a[i].sqrMagnitude > maxSq) a[i] = a[i].normalized * max;
	}

	public void ApplyShearForce(Vector2 worldPos, Vector2 vel, float radiusOverride, float strength)
	{
		if (!built || shearK <= 0.01f || vel.sqrMagnitude < 1e-4f) return;
		float r = Mathf.Max(0.2f, radiusOverride > 0f ? radiusOverride : pressRadius) * 1.5f;
		float str = Mathf.Clamp(strength, 0.1f, 2f);
		for (int i = 0; i < pointCount; i++)
		{
			float dist = Vector2.Distance(points[i].position, worldPos);
			if (dist > r) continue;
			float f = 1f - dist / r; f *= f;
			points[i].AddForce(vel * (shearK * f * str), ForceMode2D.Force);
		}
	}

	void RefreshEdgeRest()
	{
		for (int i = 0; i < pointCount; i++)
			edgeRestLengths[i] = Vector2.Distance(restOffsets[i], restOffsets[(i + 1) % pointCount]);
	}

	public void ResetShape()
	{
		if (!built || initialRestOffsets == null) return;
		for (int i = 0; i < pointCount; i++) { restOffsets[i] = initialRestOffsets[i]; restRadii[i] = restOffsets[i].magnitude; }
		restArea = initialRestArea; restPerimeter = Peri(restOffsets); RefreshEdgeRest();
		releaseTimer = 0f; claySettled = true;
		if (clayOffset != null) { System.Array.Clear(clayOffset, 0, clayOffset.Length); System.Array.Clear(clayTarget, 0, clayTarget.Length); }
	}

	void AreaConstraint()
	{
		if (areaConstraintStrength <= 0f || restArea <= 1e-4f) return;
		float strength = twoFingerStretchActive ? areaConstraintStrength * 0.08f : (pressActiveCount > 0 ? areaConstraintStrength * 0.4f : areaConstraintStrength * 0.12f);
		float area = ComputeArea(), err = (restArea - area) / restArea;
		if (Mathf.Abs(err) < (pressActiveCount > 0 ? 0.002f : 0.01f)) return;
		float push = err * strength * (1f + Mathf.Clamp01((1f - area / restArea) * 5f) * densifyMax);
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 o = points[i].position - cachedCenter; float sq = o.sqrMagnitude;
			if (sq < 1e-6f) continue;
			points[i].AddForce(o * (push / Mathf.Sqrt(sq)), ForceMode2D.Force);
		}
	}

	void ShapeRestore()
	{
		if (shapeSpringK <= 0f) return;
		float mul = twoFingerStretchActive ? pressedShapeMul * 0.12f : (pressActiveCount > 0 ? pressedShapeMul : releaseShapeMul);
		float k = shapeSpringK * mul, d = shapeDamp * mul;
		if (k <= 0.001f) return;
		float snap = pressActiveCount <= 0 && !twoFingerStretchActive ? 0.35f * Time.fixedDeltaTime * 8f : 0f;
		float invR = radius > 1e-4f ? 1f / radius : 1f;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 rest = restOffsets[i];
			Vector2 target = cachedCenter + new Vector2(rest.x * cachedCos - rest.y * cachedSin, rest.x * cachedSin + rest.y * cachedCos);
			var rb = points[i];
			Vector2 pos = rb.position;
			rb.AddForce(((target - pos) * k - rb.linearVelocity * d) * Mathf.Lerp(2.5f, 1f, Mathf.Clamp01(restRadii[i] * invR)), ForceMode2D.Force);
			if (snap > 0f) { rb.position = Vector2.Lerp(pos, target, snap); rb.linearVelocity *= 0.92f; }
		}
	}

	void Pressure()
	{
		if (pressure <= 0f || pressActiveCount <= 0) return;
		float p = pressure * 0.4f;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 o = points[i].position - cachedCenter; float sq = o.sqrMagnitude;
			if (sq < 1e-6f) continue;
			points[i].AddForce(o * (p / Mathf.Sqrt(sq)), ForceMode2D.Force);
		}
	}

	void SurfaceTension()
	{
		if (surfaceTensionK <= 0.001f || restPerimeter <= 1e-4f) return;
		float k = twoFingerStretchActive ? surfaceTensionK * 0.08f : (pressActiveCount > 0 ? surfaceTensionK : surfaceTensionK * 0.1f);
		float tension = (ComputePerimeter() - restPerimeter) * k;
		if (Mathf.Abs(tension) < 1e-4f) return;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 mid = (points[(i - 1 + pointCount) % pointCount].position + points[(i + 1) % pointCount].position) * 0.5f;
			Vector2 dir = mid - points[i].position;
			if (dir.sqrMagnitude < 1e-6f) continue;
			points[i].AddForce(dir.normalized * tension, ForceMode2D.Force);
		}
	}

	void StretchStiffen()
	{
		if (!stretchStiffen) return;
		for (int i = 0; i < edgeJoints.Length; i++)
		{
			var j = edgeJoints[i]; if (j == null || j.connectedBody == null) continue;
			float ratio = 1f - Mathf.Abs(Vector2.Distance(points[i].position, j.connectedBody.position) - edgeRestLengths[i]) / stretchChangeMax;
			if (ratio < 0.05f) ratio = 0.05f;
			j.frequency = Mathf.Min(edgeFrequency / (ratio * ratio * ratio), maxEdgeFrequency);
		}
	}

	void EnforceTopology()
	{
		for (int i = 0; i < pointCount; i++)
		{
			var rb = points[i];
			Vector2 from = rb.position - cachedCenter; float sq = from.sqrMagnitude;
			if (sq < 1e-8f) { from = restOffsets[i]; sq = from.sqrMagnitude; if (sq < 1e-8f) continue; }
			float mag = Mathf.Sqrt(sq), minR = restRadii[i] * minRadiusFactor, maxR = restRadii[i] * maxRadiusFactor * (twoFingerStretchActive ? 1.8f : 1f);
			if (mag < minR) { rb.position = cachedCenter + from * (minR / mag); rb.linearVelocity *= 0.5f; }
			else if (mag > maxR) { rb.position = cachedCenter + from * (maxR / mag); rb.linearVelocity *= 0.7f; }
		}
		for (int i = 0; i < pointCount; i++)
		{
			int n = (i + 1) % pointCount;
			var a = points[i]; var b = points[n];
			Vector2 ab = b.position - a.position; float sq = ab.sqrMagnitude; if (sq < 1e-8f) continue;
			float dist = Mathf.Sqrt(sq), maxD = edgeRestLengths[i] * maxEdgeStretch * (twoFingerStretchActive ? 1.8f : 1f), minD = edgeRestLengths[i] * minEdgeFactor;
			if (dist > maxD || dist < minD)
			{
				float want = dist > maxD ? maxD : minD;
				Vector2 mid = (a.position + b.position) * 0.5f, dir = ab / dist;
				a.position = mid - dir * (want * 0.5f); b.position = mid + dir * (want * 0.5f);
				if (dist > maxD) { a.linearVelocity *= 0.75f; b.linearVelocity *= 0.75f; }
			}
		}
	}

	void UpdateVisual()
	{
		if (mesh == null || meshVerts == null) return;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 c = clayOffset[i];
			Vector2 off = new Vector2(c.x * cachedCos - c.y * cachedSin, c.x * cachedSin + c.y * cachedCos);
			meshVerts[i] = transform.InverseTransformPoint(points[i].position + off);
		}
		for (int r = 1; r < clayRingCount; r++)
		{
			float s = clayRingScale[r];
			int baseIdx = r * pointCount;
			for (int i = 0; i < pointCount; i++)
			{
				Vector2 c = clayOffset[baseIdx + i];
				Vector2 off = new Vector2(c.x * cachedCos - c.y * cachedSin, c.x * cachedSin + c.y * cachedCos);
				meshVerts[baseIdx + i] = transform.InverseTransformPoint(cachedCenter + (points[i].position - cachedCenter) * s + off * s);
			}
		}
		meshVerts[clayCenterIndex] = transform.InverseTransformPoint(cachedCenter);
		mesh.vertices = meshVerts;
		mesh.bounds = new Bounds(meshVerts[clayCenterIndex], new Vector3(radius * 4f, radius * 4f, 0.1f));
		if (outline != null && outline.enabled)
		{
			for (int i = 0; i < pointCount; i++) outlineBuf[i] = transform.TransformPoint(meshVerts[i]);
			outline.SetPositions(outlineBuf);
		}
	}

	public Vector2 GetCenter()
	{
		Vector2 c = Vector2.zero;
		for (int i = 0; i < points.Length; i++) c += points[i].position;
		return c / points.Length;
	}

	float ComputeArea()
	{
		float a = 0f;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 p = points[i].position, q = points[(i + 1) % pointCount].position;
			a += p.x * q.y - q.x * p.y;
		}
		return Mathf.Abs(a) * 0.5f;
	}

	float ComputePerimeter() { return PeriPoints(); }
	float PeriPoints()
	{
		float p = 0f;
		for (int i = 0; i < pointCount; i++) p += Vector2.Distance(points[i].position, points[(i + 1) % pointCount].position);
		return p;
	}
	float Peri(Vector2[] v)
	{
		float p = 0f;
		for (int i = 0; i < v.Length; i++) p += Vector2.Distance(v[i], v[(i + 1) % v.Length]);
		return p;
	}

	float BodyAngle(Vector2 center)
	{
		float sum = 0f; int used = 0, step = Mathf.Max(1, pointCount >> 2);
		for (int i = 0; i < pointCount; i += step)
		{
			Vector2 cur = points[i].position - center;
			if (cur.sqrMagnitude < 1e-4f || restRadii[i] < 1e-4f) continue;
			sum += Mathf.Atan2(cur.y, cur.x) - Mathf.Atan2(restOffsets[i].y, restOffsets[i].x);
			used++;
		}
		return used > 0 ? sum / used : 0f;
	}

	public bool IsNearBody(Vector2 worldPos, float extra)
	{
		if (!built) return false;
		if (ContainsWorldPoint(worldPos)) return true;
		float best = float.MaxValue;
		for (int i = 0; i < points.Length; i++)
		{
			float d = DistSeg(worldPos, points[i].position, points[(i + 1) % points.Length].position);
			if (d < best) best = d;
		}
		return best <= extra;
	}

	public bool ContainsWorldPoint(Vector2 p)
	{
		if (!built || points == null || points.Length < 3) return false;
		bool inside = false;
		for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
		{
			Vector2 pi = points[i].position, pj = points[j].position;
			if (((pi.y > p.y) != (pj.y > p.y)) && (p.x < (pj.x - pi.x) * (p.y - pi.y) / (pj.y - pi.y + 1e-6f) + pi.x))
				inside = !inside;
		}
		return inside;
	}

	public Rigidbody2D FindNearestPoint(Vector2 worldPos, float maxDist) { int i; return FindNearestPoint(worldPos, maxDist, out i); }
	public Rigidbody2D FindNearestPoint(Vector2 worldPos, float maxDist, out int index)
	{
		index = -1; if (!built) return null;
		Rigidbody2D best = null; float bestD = maxDist;
		for (int i = 0; i < points.Length; i++)
		{
			float d = Vector2.Distance(worldPos, points[i].position);
			if (d < bestD) { bestD = d; best = points[i]; index = i; }
		}
		return best;
	}
	public Rigidbody2D FindNearestPointAny(Vector2 worldPos, out int index) { return FindNearestPoint(worldPos, float.MaxValue, out index); }
	public Rigidbody2D GetPoint(int index) { return built && (uint)index < (uint)points.Length ? points[index] : null; }

	void ClearChildren()
	{
		for (int i = transform.childCount - 1; i >= 0; i--)
		{
			var c = transform.GetChild(i).gameObject;
			if (Application.isPlaying) Destroy(c); else DestroyImmediate(c);
		}
		if (mesh) { if (Application.isPlaying) Destroy(mesh); else DestroyImmediate(mesh); mesh = null; }
		if (fillMat) { if (Application.isPlaying) Destroy(fillMat); else DestroyImmediate(fillMat); fillMat = null; }
		built = false; twoFingerStretchActive = false; points = null; restUvs = null; clayRest = clayOffset = clayTarget = null;
		clayRingScale = null; clayVertCount = 0; outlineBuf = null; claySettled = true;
		for (int i = 0; i < activePresses.Length; i++) activePresses[i].active = false;
	}

	static Material MakeMat(Color c, Texture t)
	{
		Shader s = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Unlit/Color");
		var m = new Material(s) { color = c }; if (t) m.mainTexture = t; return m;
	}

	float SignedArea(List<Vector2> s)
	{
		float a = 0f;
		for (int i = 0; i < s.Count; i++) { Vector2 p = s[i], q = s[(i + 1) % s.Count]; a += p.x * q.y - q.x * p.y; }
		return a * 0.5f;
	}
	void EnsureCCW(List<Vector2> s) { if (SignedArea(s) < 0f) s.Reverse(); }
	float DistSeg(Vector2 p, Vector2 a, Vector2 b)
	{
		Vector2 ab = b - a; float len2 = ab.sqrMagnitude;
		if (len2 < 1e-6f) return Vector2.Distance(p, a);
		float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
		return Vector2.Distance(p, a + ab * t);
	}
	float Avg(float[] a) { float s = 0f; for (int i = 0; i < a.Length; i++) s += a[i]; return s / a.Length; }
}
