using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Softbody that can be built from a sprite physics shape (preferred) or a circle fallback.
/// </summary>
public class SquishySoftBody : MonoBehaviour
{
	[Header("Shape")]
	[SerializeField] int pointCount = 20;
	[SerializeField] float radius = 1.2f;
	[SerializeField] bool useSpritePhysicsShape = true;
	[SerializeField] bool useRuntimeAlphaShape = true;
	[SerializeField, Range(0.01f, 0.99f)] float alphaThreshold = 0.12f;
	[SerializeField] int alphaScanStep = 2;
	[SerializeField] float pointRadius = 0.12f;
	[SerializeField] float pointMass = 0.28f;
	[SerializeField] float linearDrag = 1.1f;
	[SerializeField] float angularDrag = 0.8f;

	[Header("Springs")]
	[SerializeField] float edgeFrequency = 7f;
	[SerializeField] float edgeDamping = 0.75f;
	[SerializeField] float crossFrequency = 4f;
	[SerializeField] float crossDamping = 0.55f;
	[SerializeField] bool connectSkipOne = true;
	[SerializeField] bool connectDiameter = true;

	[Header("Stretch stiffen")]
	[SerializeField] bool stretchStiffen = true;
	[SerializeField] float stretchChangeMax = 0.4f;
	[SerializeField] float maxEdgeFrequency = 16f;

	[Header("Shape restore / volume")]
	[SerializeField] float shapeSpringK = 18f;
	[SerializeField] float shapeDamp = 5f;
	[SerializeField] float pressure = 0.6f;
	[SerializeField] float areaConstraintStrength = 4f;
	[SerializeField] float pressedShapeMul = 0.45f;
	[SerializeField] float releaseShapeMul = 0.55f;

	[Header("Squish (elastic compress + bulge)")]
	[SerializeField] float squishCompress = 0.28f;
	[SerializeField] float squishBulge = 0.7f;
	[SerializeField] float squishFollow = 22f;
	[SerializeField] float squishReturn = 12f;
	[SerializeField] float maxSquish = 0.5f;
	[SerializeField] float rimBulgeForce = 28f;
	[SerializeField] int clayInteriorRings = 4;

	[Header("Anti fold / intersection")]
	[SerializeField] float minRadiusFactor = 0.35f;
	[SerializeField] float maxRadiusFactor = 1.6f;
	[SerializeField] float maxEdgeStretch = 1.65f;
	[SerializeField] float minEdgeFactor = 0.35f;
	[SerializeField] bool keepWindingOrder = true;

	[Header("Press feel")]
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
	Vector2[] restOffsets;
	Vector2[] restUvs;
	float[] restRadii;
	float[] edgeRestLengths;
	SpringJoint2D[] edgeJoints;
	LineRenderer outline;
	MeshFilter meshFilter;
	MeshRenderer meshRenderer;
	Mesh mesh;
	Vector3[] meshVerts;
	Vector2[] meshUv;
	int[] meshTris;
	Material fillMat;
	bool built;
	float restArea;
	float initialRestArea;
	int pressActiveCount;
	float shapeScale = 1f;
	Vector2 shapeCenterLocal;
	Vector2[] initialRestOffsets;

	// Fill mesh: boundary tracks physics; interior rings hold elastic squish offsets.
	int clayVertCount;
	int clayRingCount;
	float[] clayRingScale;
	Vector2[] clayRest;
	Vector2[] clayOffset;
	Vector2[] clayTarget;
	int clayCenterIndex;

	struct PressSample
	{
		public bool active;
		public Vector2 worldPos;
		public float strength;
		public float radius;
	}

	PressSample[] activePresses = new PressSample[8];

	public Rigidbody2D[] Points { get { return points; } }
	public bool IsBuilt { get { return built; } }
	public float Radius { get { return radius; } }
	public int PointCount { get { return built ? pointCount : 0; } }

	public void ConfigureForDemo(int newPointCount, float newRadius, float newShapeSpringK, float newPressure, float newEdgeFrequency)
	{
		pointCount = newPointCount;
		radius = newRadius;
		shapeSpringK = newShapeSpringK;
		pressure = newPressure;
		edgeFrequency = newEdgeFrequency;
	}

	public void ConfigureShapeSource(bool usePhysicsShape, bool useAlphaShapeRuntime, float alphaThresh, int scanStep)
	{
		useSpritePhysicsShape = usePhysicsShape;
		useRuntimeAlphaShape = useAlphaShapeRuntime;
		alphaThreshold = Mathf.Clamp(alphaThresh, 0.01f, 0.99f);
		alphaScanStep = Mathf.Max(1, scanStep);
	}

	public void SetSprite(Sprite sprite)
	{
		sourceSprite = sprite;
		if (built)
			ApplySpriteToMaterial();
	}

	void Awake()
	{
		if (!built)
			Build();
	}

	void OnDestroy()
	{
		if (mesh != null)
			Destroy(mesh);
		if (fillMat != null)
			Destroy(fillMat);
	}

	[ContextMenu("Rebuild")]
	public void Build()
	{
		ClearChildren();

		pointCount = Mathf.Clamp(pointCount, 8, 32);
		List<Vector2> shape = BuildLocalShape();
		if (shape == null || shape.Count < 3)
		{
			shape = BuildCircleShape();
		}
		pointCount = Mathf.Clamp(shape.Count, 3, 128);

		points = new Rigidbody2D[pointCount];
		restOffsets = new Vector2[pointCount];
		restRadii = new float[pointCount];
		edgeRestLengths = new float[pointCount];
		edgeJoints = new SpringJoint2D[pointCount];

		for (int i = 0; i < pointCount; i++)
		{
			Vector2 local = shape[i];
			restOffsets[i] = local;
			restRadii[i] = local.magnitude;

			GameObject go = new GameObject("Point_" + i);
			go.transform.SetParent(transform, false);
			go.transform.localPosition = local;
			go.layer = gameObject.layer;

			Rigidbody2D rb = go.AddComponent<Rigidbody2D>();
			rb.mass = pointMass;
			rb.linearDamping = linearDrag;
			rb.angularDamping = angularDrag;
			rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
			rb.interpolation = RigidbodyInterpolation2D.Interpolate;
			rb.constraints = RigidbodyConstraints2D.FreezeRotation;

			CircleCollider2D col = go.AddComponent<CircleCollider2D>();
			col.radius = pointRadius;

			points[i] = rb;
		}

		for (int i = 0; i < pointCount; i++)
		{
			for (int j = i + 1; j < pointCount; j++)
				Physics2D.IgnoreCollision(points[i].GetComponent<Collider2D>(), points[j].GetComponent<Collider2D>(), true);
		}

		BuildEdgeSprings();
		BuildCrossSprings();
		BuildVisual();

		restArea = ComputeArea();
		initialRestArea = restArea;
		initialRestOffsets = new Vector2[pointCount];
		for (int i = 0; i < pointCount; i++)
			initialRestOffsets[i] = restOffsets[i];
		radius = EstimateRadiusFromRest();
		built = true;
	}

	List<Vector2> BuildLocalShape()
	{
		restUvs = null;

		if (sourceSprite == null)
			return BuildCircleShape();

		if (useSpritePhysicsShape)
		{
			List<Vector2> biggest = null;
			int shapeCount = sourceSprite.GetPhysicsShapeCount();
			for (int i = 0; i < shapeCount; i++)
			{
				List<Vector2> shape = new List<Vector2>();
				sourceSprite.GetPhysicsShape(i, shape);
				if (shape == null || shape.Count < 3)
					continue;

				if (biggest == null || Mathf.Abs(SignedArea(shape)) > Mathf.Abs(SignedArea(biggest)))
					biggest = shape;
			}

			if (biggest != null && biggest.Count >= 3)
			{
				List<Vector2> local = new List<Vector2>(biggest);
				EnsureCounterClockwise(local);
				List<Vector2> fitted = FitShapeKeepAspect(local);
				restUvs = BuildUvsFromLocalPoints(fitted);
				return ResamplePolygonKeepUvs(fitted, Mathf.Clamp(pointCount, 8, 40));
			}
		}

		if (useRuntimeAlphaShape)
		{
			List<Vector2> alphaShape;
			List<Vector2> alphaUvs;
			if (TryBuildShapeFromAlpha(out alphaShape, out alphaUvs))
			{
				List<Vector2> fitted = FitShapeKeepAspect(alphaShape);
				int target = Mathf.Clamp(pointCount, 8, 40);
				List<Vector2> resampled = ResamplePolygon(fitted, target);
				restUvs = ResampleUvsWithPolygon(fitted, alphaUvs, resampled);
				return resampled;
			}
		}

		return BuildCircleShape();
	}

	bool TryBuildShapeFromAlpha(out List<Vector2> localPoints, out List<Vector2> uvs)
	{
		localPoints = null;
		uvs = null;

		if (sourceSprite == null || sourceSprite.texture == null)
			return false;

		Texture2D tex = sourceSprite.texture;
		if (!tex.isReadable)
		{
			Debug.LogWarning("SquishySoftBody: Source sprite texture is not Read/Write enabled. Falling back to circle/physics shape.");
			return false;
		}

		Rect tr = sourceSprite.textureRect;
		int minX = Mathf.FloorToInt(tr.xMin);
		int minY = Mathf.FloorToInt(tr.yMin);
		int maxX = Mathf.CeilToInt(tr.xMax) - 1;
		int maxY = Mathf.CeilToInt(tr.yMax) - 1;
		int step = Mathf.Max(1, alphaScanStep);

		int startX = -1;
		int startY = -1;
		for (int y = minY; y <= maxY && startX < 0; y += step)
		{
			for (int x = minX; x <= maxX; x += step)
			{
				if (!IsAlphaSolid(tex, x, y, alphaThreshold))
					continue;
				if (!IsAlphaSolid(tex, x - step, y, alphaThreshold))
				{
					startX = x;
					startY = y;
					break;
				}
			}
		}

		if (startX < 0)
			return false;

		List<Vector2Int> contourPx = TraceMooreContour(tex, startX, startY, minX, minY, maxX, maxY, step);
		if (contourPx == null || contourPx.Count < 8)
			return false;

		localPoints = new List<Vector2>(contourPx.Count);
		uvs = new List<Vector2>(contourPx.Count);
		float ppu = sourceSprite.pixelsPerUnit;
		Vector2 pivot = sourceSprite.pivot;

		for (int i = 0; i < contourPx.Count; i++)
		{
			int x = contourPx[i].x;
			int y = contourPx[i].y;
			float lx = (x - tr.x - pivot.x) / ppu;
			float ly = (y - tr.y - pivot.y) / ppu;
			localPoints.Add(new Vector2(lx, ly));
			uvs.Add(new Vector2((x + 0.5f) / tex.width, (y + 0.5f) / tex.height));
		}

		if (SignedArea(localPoints) < 0f)
		{
			localPoints.Reverse();
			uvs.Reverse();
		}

		return localPoints.Count >= 8;
	}

	List<Vector2Int> TraceMooreContour(Texture2D tex, int startX, int startY, int minX, int minY, int maxX, int maxY, int step)
	{
		// 8-neighborhood clockwise from East.
		int[] dx = { step, step, 0, -step, -step, -step, 0, step };
		int[] dy = { 0, -step, -step, -step, 0, step, step, step };

		List<Vector2Int> contour = new List<Vector2Int>(256);
		int x = startX;
		int y = startY;
		int dir = 0; // start looking from East after entering from West
		int guard = 0;
		const int maxGuard = 8192;

		do
		{
			contour.Add(new Vector2Int(x, y));

			bool moved = false;
			// Prefer turning left for outer boundary.
			int startDir = (dir + 6) % 8;
			for (int i = 0; i < 8; i++)
			{
				int nd = (startDir + i) % 8;
				int nx = x + dx[nd];
				int ny = y + dy[nd];
				if (nx < minX || ny < minY || nx > maxX || ny > maxY)
					continue;
				if (!IsAlphaSolid(tex, nx, ny, alphaThreshold))
					continue;

				x = nx;
				y = ny;
				dir = nd;
				moved = true;
				break;
			}

			if (!moved)
				break;

			guard++;
			if (guard > maxGuard)
				break;

			if (x == startX && y == startY && contour.Count >= 8)
				break;
		}
		while (true);

		if (contour.Count > 2 && contour[0] == contour[contour.Count - 1])
			contour.RemoveAt(contour.Count - 1);

		return contour.Count >= 8 ? contour : null;
	}

	bool IsAlphaSolid(Texture2D tex, int x, int y, float threshold)
	{
		if (x < 0 || y < 0 || x >= tex.width || y >= tex.height)
			return false;
		return tex.GetPixel(x, y).a >= threshold;
	}

	List<Vector2> BuildCircleShape()
	{
		List<Vector2> shape = new List<Vector2>(pointCount);
		restUvs = new Vector2[pointCount];
		for (int i = 0; i < pointCount; i++)
		{
			float ang = (Mathf.PI * 2f * i) / pointCount;
			shape.Add(new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * radius);
			restUvs[i] = new Vector2(0.5f + Mathf.Cos(ang) * 0.5f, 0.5f + Mathf.Sin(ang) * 0.5f);
		}
		shapeCenterLocal = Vector2.zero;
		shapeScale = 1f;
		return shape;
	}

	List<Vector2> FitShapeKeepAspect(List<Vector2> shape)
	{
		Vector2 min = shape[0];
		Vector2 max = shape[0];
		for (int i = 1; i < shape.Count; i++)
		{
			min = Vector2.Min(min, shape[i]);
			max = Vector2.Max(max, shape[i]);
		}

		shapeCenterLocal = (min + max) * 0.5f;
		Vector2 size = max - min;
		float maxDim = Mathf.Max(size.x, size.y);
		if (maxDim < 0.0001f)
			maxDim = 1f;
		shapeScale = (radius * 2f) / maxDim;

		List<Vector2> result = new List<Vector2>(shape.Count);
		for (int i = 0; i < shape.Count; i++)
			result.Add((shape[i] - shapeCenterLocal) * shapeScale);

		EnsureCounterClockwise(result);
		return result;
	}

	Vector2[] BuildUvsFromLocalPoints(List<Vector2> fittedLocal)
	{
		Vector2[] uvs = new Vector2[fittedLocal.Count];
		if (sourceSprite == null || sourceSprite.texture == null)
		{
			for (int i = 0; i < fittedLocal.Count; i++)
				uvs[i] = new Vector2(0.5f, 0.5f);
			return uvs;
		}

		Texture2D tex = sourceSprite.texture;
		Rect tr = sourceSprite.textureRect;
		float ppu = sourceSprite.pixelsPerUnit;
		Vector2 pivot = sourceSprite.pivot;

		for (int i = 0; i < fittedLocal.Count; i++)
		{
			// Inverse of FitShapeKeepAspect: unscaled local around sprite pivot space.
			Vector2 unscaled = fittedLocal[i] / shapeScale + shapeCenterLocal;
			float px = unscaled.x * ppu + pivot.x + tr.x;
			float py = unscaled.y * ppu + pivot.y + tr.y;
			uvs[i] = new Vector2(px / tex.width, py / tex.height);
		}
		return uvs;
	}

	Vector2[] ResampleUvsWithPolygon(List<Vector2> srcPoly, IList<Vector2> srcUvs, List<Vector2> dstPoly)
	{
		Vector2[] result = new Vector2[dstPoly.Count];
		if (srcPoly == null || srcUvs == null || srcPoly.Count == 0)
		{
			for (int i = 0; i < result.Length; i++)
				result[i] = new Vector2(0.5f, 0.5f);
			return result;
		}

		float srcPerim = 0f;
		float[] srcCum = new float[srcPoly.Count + 1];
		for (int i = 0; i < srcPoly.Count; i++)
		{
			srcCum[i] = srcPerim;
			srcPerim += Vector2.Distance(srcPoly[i], srcPoly[(i + 1) % srcPoly.Count]);
		}
		srcCum[srcPoly.Count] = srcPerim;
		if (srcPerim < 0.0001f)
		{
			for (int i = 0; i < result.Length; i++)
				result[i] = srcUvs[0];
			return result;
		}

		float dstPerim = 0f;
		float[] dstCum = new float[dstPoly.Count];
		for (int i = 0; i < dstPoly.Count; i++)
		{
			dstCum[i] = dstPerim;
			dstPerim += Vector2.Distance(dstPoly[i], dstPoly[(i + 1) % dstPoly.Count]);
		}

		for (int i = 0; i < dstPoly.Count; i++)
		{
			float t = (dstCum[i] / Mathf.Max(dstPerim, 0.0001f)) * srcPerim;
			int seg = 0;
			while (seg < srcPoly.Count - 1 && srcCum[seg + 1] < t)
				seg++;
			float segLen = Mathf.Max(0.0001f, srcCum[seg + 1] - srcCum[seg]);
			float lt = Mathf.Clamp01((t - srcCum[seg]) / segLen);
			int i0 = seg % srcUvs.Count;
			int i1 = (seg + 1) % srcUvs.Count;
			result[i] = Vector2.Lerp(srcUvs[i0], srcUvs[i1], lt);
		}
		return result;
	}

	List<Vector2> ResamplePolygonKeepUvs(List<Vector2> shape, int targetCount)
	{
		List<Vector2> resampled = ResamplePolygon(shape, targetCount);
		if (restUvs != null && restUvs.Length == shape.Count)
			restUvs = ResampleUvsWithPolygon(shape, restUvs, resampled);
		else
			restUvs = BuildUvsFromLocalPoints(resampled);
		return resampled;
	}

	List<Vector2> ResamplePolygon(List<Vector2> shape, int targetCount)
	{
		targetCount = Mathf.Clamp(targetCount, 8, 64);
		if (shape.Count <= targetCount)
		{
			List<Vector2> copy = new List<Vector2>(shape);
			EnsureCounterClockwise(copy);
			return copy;
		}

		float perimeter = 0f;
		for (int i = 0; i < shape.Count; i++)
		{
			Vector2 a = shape[i];
			Vector2 b = shape[(i + 1) % shape.Count];
			perimeter += Vector2.Distance(a, b);
		}
		if (perimeter < 0.0001f)
			return shape;

		float step = perimeter / targetCount;
		float accumulated = 0f;
		List<Vector2> sampled = new List<Vector2>(targetCount);
		sampled.Add(shape[0]);
		float nextSample = step;

		for (int i = 0; i < shape.Count; i++)
		{
			Vector2 a = shape[i];
			Vector2 b = shape[(i + 1) % shape.Count];
			float seg = Vector2.Distance(a, b);
			while (accumulated + seg >= nextSample && sampled.Count < targetCount)
			{
				float t = (nextSample - accumulated) / seg;
				sampled.Add(Vector2.Lerp(a, b, t));
				nextSample += step;
			}
			accumulated += seg;
		}

		EnsureCounterClockwise(sampled);
		return sampled;
	}

	void BuildEdgeSprings()
	{
		for (int i = 0; i < pointCount; i++)
		{
			int next = (i + 1) % pointCount;
			SpringJoint2D joint = points[i].gameObject.AddComponent<SpringJoint2D>();
			joint.connectedBody = points[next];
			joint.autoConfigureDistance = false;
			joint.distance = Vector2.Distance(points[i].position, points[next].position);
			joint.frequency = edgeFrequency;
			joint.dampingRatio = edgeDamping;
			joint.enableCollision = false;

			edgeJoints[i] = joint;
			edgeRestLengths[i] = joint.distance;
		}
	}

	void BuildCrossSprings()
	{
		if (connectSkipOne)
		{
			for (int i = 0; i < pointCount; i++)
			{
				int next = (i + 2) % pointCount;
				if (next <= i)
					continue;

				SpringJoint2D joint = points[i].gameObject.AddComponent<SpringJoint2D>();
				joint.connectedBody = points[next];
				joint.autoConfigureDistance = false;
				joint.distance = Vector2.Distance(points[i].position, points[next].position);
				joint.frequency = crossFrequency;
				joint.dampingRatio = crossDamping;
				joint.enableCollision = false;
			}
		}

		if (connectDiameter && pointCount >= 8)
		{
			int half = pointCount / 2;
			for (int i = 0; i < half; i++)
			{
				SpringJoint2D joint = points[i].gameObject.AddComponent<SpringJoint2D>();
				joint.connectedBody = points[i + half];
				joint.autoConfigureDistance = false;
				joint.distance = Vector2.Distance(points[i].position, points[i + half].position);
				joint.frequency = crossFrequency * 0.9f;
				joint.dampingRatio = crossDamping;
				joint.enableCollision = false;
			}
		}
	}

	void BuildVisual()
	{
		GameObject outlineGo = new GameObject("Outline");
		outlineGo.transform.SetParent(transform, false);
		outline = outlineGo.AddComponent<LineRenderer>();
		outline.useWorldSpace = true;
		outline.loop = true;
		outline.widthMultiplier = outlineWidth;
		outline.positionCount = pointCount;
		outline.material = CreateSpriteMaterial(outlineColor, null);
		outline.startColor = outlineColor;
		outline.endColor = outlineColor;
		outline.sortingOrder = 2;
		outline.numCornerVertices = 4;
		outline.numCapVertices = 4;
		outline.enabled = showOutline;

		GameObject fillGo = new GameObject("Fill");
		fillGo.transform.SetParent(transform, false);
		meshFilter = fillGo.AddComponent<MeshFilter>();
		meshRenderer = fillGo.AddComponent<MeshRenderer>();
		fillMat = CreateSpriteMaterial(fillColor, null);
		meshRenderer.sharedMaterial = fillMat;
		meshRenderer.sortingOrder = 1;

		mesh = new Mesh();
		mesh.name = "SquishyClayFill";
		meshFilter.sharedMesh = mesh;

		BuildClayLattice();
		ApplySpriteToMaterial();
	}

	void BuildClayLattice()
	{
		clayRingCount = Mathf.Clamp(clayInteriorRings, 2, 8);
		// Scales: 1 = boundary, then inward rings, last before center.
		clayRingScale = new float[clayRingCount];
		for (int r = 0; r < clayRingCount; r++)
			clayRingScale[r] = 1f - (r / (float)clayRingCount);

		clayVertCount = pointCount * clayRingCount + 1;
		clayCenterIndex = clayVertCount - 1;
		clayRest = new Vector2[clayVertCount];
		clayOffset = new Vector2[clayVertCount];
		clayTarget = new Vector2[clayVertCount];
		meshVerts = new Vector3[clayVertCount];
		meshUv = new Vector2[clayVertCount];

		if (restUvs == null || restUvs.Length != pointCount)
			restUvs = BuildUvsFromLocalPoints(new List<Vector2>(restOffsets));

		Vector2 centerUv = Vector2.zero;
		for (int i = 0; i < pointCount; i++)
			centerUv += restUvs[i];
		centerUv /= pointCount;
		centerUv.x = (centerUv.x - 0.5f) * uvScale.x + 0.5f + uvOffset.x;
		centerUv.y = (centerUv.y - 0.5f) * uvScale.y + 0.5f + uvOffset.y;

		for (int r = 0; r < clayRingCount; r++)
		{
			float s = clayRingScale[r];
			for (int i = 0; i < pointCount; i++)
			{
				int idx = r * pointCount + i;
				clayRest[idx] = restOffsets[i] * s;
				clayOffset[idx] = Vector2.zero;
				clayTarget[idx] = Vector2.zero;

				Vector2 uv = Vector2.Lerp(centerUv, ApplyUvAdjust(restUvs[i]), s);
				meshUv[idx] = uv;
			}
		}

		clayRest[clayCenterIndex] = Vector2.zero;
		clayOffset[clayCenterIndex] = Vector2.zero;
		clayTarget[clayCenterIndex] = Vector2.zero;
		meshUv[clayCenterIndex] = centerUv;

		meshTris = BuildClayTriangles();
	}

	Vector2 ApplyUvAdjust(Vector2 uv)
	{
		uv.x = (uv.x - 0.5f) * uvScale.x + 0.5f + uvOffset.x;
		uv.y = (uv.y - 0.5f) * uvScale.y + 0.5f + uvOffset.y;
		return uv;
	}

	int[] BuildClayTriangles()
	{
		List<int> indices = new List<int>(pointCount * clayRingCount * 6);
		for (int r = 0; r < clayRingCount - 1; r++)
		{
			int ringA = r * pointCount;
			int ringB = (r + 1) * pointCount;
			for (int i = 0; i < pointCount; i++)
			{
				int i1 = (i + 1) % pointCount;
				int a0 = ringA + i;
				int a1 = ringA + i1;
				int b0 = ringB + i;
				int b1 = ringB + i1;
				indices.Add(a0);
				indices.Add(a1);
				indices.Add(b1);
				indices.Add(a0);
				indices.Add(b1);
				indices.Add(b0);
			}
		}

		int inner = (clayRingCount - 1) * pointCount;
		for (int i = 0; i < pointCount; i++)
		{
			int i1 = (i + 1) % pointCount;
			indices.Add(inner + i);
			indices.Add(inner + i1);
			indices.Add(clayCenterIndex);
		}

		return indices.ToArray();
	}

	void BuildUvs()
	{
		if (meshUv == null || clayVertCount <= 0)
			return;

		if (restUvs == null || restUvs.Length != pointCount)
			restUvs = BuildUvsFromLocalPoints(new List<Vector2>(restOffsets));

		Vector2 centerUv = Vector2.zero;
		for (int i = 0; i < pointCount; i++)
			centerUv += restUvs[i];
		centerUv /= Mathf.Max(1, pointCount);
		centerUv = ApplyUvAdjust(centerUv);

		for (int r = 0; r < clayRingCount; r++)
		{
			float s = clayRingScale[r];
			for (int i = 0; i < pointCount; i++)
				meshUv[r * pointCount + i] = Vector2.Lerp(centerUv, ApplyUvAdjust(restUvs[i]), s);
		}
		meshUv[clayCenterIndex] = centerUv;
	}

	void ApplySpriteToMaterial()
	{
		if (fillMat == null)
			return;

		if (sourceSprite != null && sourceSprite.texture != null)
		{
			fillMat.mainTexture = sourceSprite.texture;
			fillMat.color = fillColor;
			BuildUvs();
			if (mesh != null && meshUv != null)
				mesh.uv = meshUv;
		}
		else
		{
			fillMat.mainTexture = null;
			fillMat.color = fillColor;
		}
	}

	public void SetPress(int slot, Vector2 worldPos, float strength, float radiusOverride = -1f)
	{
		if (!built || slot < 0 || slot >= activePresses.Length)
			return;

		if (strength <= 0.001f)
		{
			activePresses[slot].active = false;
			return;
		}

		activePresses[slot].active = true;
		activePresses[slot].worldPos = worldPos;
		activePresses[slot].strength = strength;
		activePresses[slot].radius = radiusOverride > 0f ? radiusOverride : pressRadius;
	}

	public void ClearPress(int slot)
	{
		if (slot < 0 || slot >= activePresses.Length)
			return;
		activePresses[slot].active = false;
	}

	void FixedUpdate()
	{
		if (!built)
			return;

		pressActiveCount = 0;
		for (int i = 0; i < activePresses.Length; i++)
		{
			if (activePresses[i].active)
				pressActiveCount++;
		}

		UpdateElasticSquish();

		ApplyAreaConstraint();
		ApplyShapeRestore();
		ApplyPressure();
		UpdateStretchStiffen();
		EnforceTopology();
		RefreshEdgeRestFromOffsets();
	}

	void LateUpdate()
	{
		if (!built)
			return;

		UpdateVisual();
	}

	/// <summary>
	/// Snap squish toward target on touch-down for responsive onset.
	/// </summary>
	public void ApplyDentImpulse(Vector2 worldPos, float strength, float radiusOverride = -1f)
	{
		if (!built || clayOffset == null)
			return;

		PressSample sample = new PressSample
		{
			active = true,
			worldPos = worldPos,
			strength = Mathf.Max(0.1f, strength),
			radius = radiusOverride > 0f ? radiusOverride : pressRadius
		};

		ClearClayTargets();
		AccumulateSquishTarget(sample);
		float snap = 0.85f;
		for (int i = 0; i < clayVertCount; i++)
			clayOffset[i] = Vector2.Lerp(clayOffset[i], clayTarget[i], snap);

		ApplyRimBulgeForces(sample);
	}

	void UpdateElasticSquish()
	{
		if (clayOffset == null || clayTarget == null)
			return;

		ClearClayTargets();

		if (pressActiveCount > 0)
		{
			for (int p = 0; p < activePresses.Length; p++)
			{
				if (!activePresses[p].active)
					continue;
				AccumulateSquishTarget(activePresses[p]);
				ApplyRimBulgeForces(activePresses[p]);
			}
		}

		float rate = (pressActiveCount > 0 ? squishFollow : squishReturn) * Time.fixedDeltaTime;
		rate = Mathf.Clamp01(rate);
		float maxOff = 0f;
		float maxT = 0f;
		int moved = 0;

		for (int i = 0; i < clayVertCount; i++)
		{
			Vector2 next = Vector2.Lerp(clayOffset[i], clayTarget[i], rate);
			if ((next - clayOffset[i]).sqrMagnitude > 0.0000001f)
				moved++;
			clayOffset[i] = next;
			float m = next.magnitude;
			if (m > maxOff)
				maxOff = m;
			float tm = clayTarget[i].magnitude;
			if (tm > maxT)
				maxT = tm;
		}

		// #region agent log
		if (pressActiveCount > 0 || maxOff > 0.002f)
		{
			SquishyAgentDebug.Log("E", "SquishySoftBody.UpdateElasticSquish", "elastic squish",
				"{\"pressing\":" + (pressActiveCount > 0 ? "true" : "false") +
				",\"moved\":" + moved +
				",\"maxOffset\":" + maxOff.ToString("F4") +
				",\"maxTarget\":" + maxT.ToString("F4") +
				",\"clayVerts\":" + clayVertCount + "}");
		}
		// #endregion
	}

	void ClearClayTargets()
	{
		for (int i = 0; i < clayVertCount; i++)
			clayTarget[i] = Vector2.zero;
	}

	/// <summary>
	/// Under finger: compress toward press. Around finger: bulge outward (gets fatter).
	/// Targets are assigned (not accumulated forever) so release returns to rest.
	/// </summary>
	void AccumulateSquishTarget(PressSample sample)
	{
		Vector2 center = GetCenter();
		float bodyAngle = EstimateBodyAngle(center);
		float cos = Mathf.Cos(-bodyAngle);
		float sin = Mathf.Sin(-bodyAngle);

		Vector2 pressLocal = sample.worldPos - center;
		pressLocal = new Vector2(
			pressLocal.x * cos - pressLocal.y * sin,
			pressLocal.x * sin + pressLocal.y * cos);

		float r = Mathf.Max(0.2f, sample.radius);
		float strength = Mathf.Clamp(sample.strength, 0.1f, 2f);

		for (int i = 0; i < clayVertCount; i++)
		{
			Vector2 rest = clayRest[i];
			float dist = Vector2.Distance(rest, pressLocal);
			if (dist > r)
				continue;

			float t = 1f - dist / r;
			float w = t * t * (3f - 2f * t);

			Vector2 radial = rest - pressLocal;
			if (radial.sqrMagnitude < 0.000001f)
				radial = rest.sqrMagnitude > 0.000001f ? rest.normalized : Vector2.right;
			else
				radial.Normalize();

			// Peak bulge in the ring around the finger (material pushed aside / wider).
			float ring = 4f * w * (1f - w);
			Vector2 compress = (pressLocal - rest);
			if (compress.sqrMagnitude > 0.000001f)
				compress.Normalize();
			else
				compress = -radial;

			Vector2 target =
				compress * (squishCompress * w * w * strength * maxSquish) +
				radial * (squishBulge * ring * strength * maxSquish);

			if (target.sqrMagnitude > maxSquish * maxSquish)
				target = target.normalized * maxSquish;

			clayTarget[i] += target;
			if (clayTarget[i].sqrMagnitude > maxSquish * maxSquish)
				clayTarget[i] = clayTarget[i].normalized * maxSquish;
		}
	}

	/// <summary>
	/// Soft outward nudge on nearby rim points so the silhouette fattens while pressed.
	/// </summary>
	void ApplyRimBulgeForces(PressSample sample)
	{
		if (rimBulgeForce <= 0.01f || points == null)
			return;

		float r = Mathf.Max(0.2f, sample.radius) * 1.35f;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 pos = points[i].position;
			float dist = Vector2.Distance(pos, sample.worldPos);
			if (dist > r)
				continue;

			float t = 1f - dist / r;
			float w = t * t * (3f - 2f * t);
			float ring = 4f * w * (1f - w);

			Vector2 away = pos - sample.worldPos;
			if (away.sqrMagnitude < 0.000001f)
				continue;
			away.Normalize();

			points[i].AddForce(away * (rimBulgeForce * ring * sample.strength), ForceMode2D.Force);
		}
	}

	void RefreshEdgeRestFromOffsets()
	{
		for (int i = 0; i < pointCount; i++)
		{
			int next = (i + 1) % pointCount;
			edgeRestLengths[i] = Vector2.Distance(restOffsets[i], restOffsets[next]);
		}
	}

	float ComputeRestAreaFromOffsets()
	{
		float area = 0f;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 a = restOffsets[i];
			Vector2 b = restOffsets[(i + 1) % pointCount];
			area += a.x * b.y - b.x * a.y;
		}
		return Mathf.Abs(area) * 0.5f;
	}

	public void ResetShape()
	{
		if (!built || initialRestOffsets == null)
			return;

		for (int i = 0; i < pointCount; i++)
		{
			restOffsets[i] = initialRestOffsets[i];
			restRadii[i] = restOffsets[i].magnitude;
		}
		restArea = initialRestArea;
		RefreshEdgeRestFromOffsets();

		if (clayOffset != null)
		{
			for (int i = 0; i < clayOffset.Length; i++)
			{
				clayOffset[i] = Vector2.zero;
				clayTarget[i] = Vector2.zero;
			}
		}
	}

	void ApplyAreaConstraint()
	{
		if (areaConstraintStrength <= 0f || restArea <= 0.0001f)
			return;

		// Keep volume support during press so rim does not collapse.
		float strength = pressActiveCount > 0 ? areaConstraintStrength * 0.4f : areaConstraintStrength * 0.35f;

		float area = ComputeArea();
		float error = (restArea - area) / restArea;
		if (Mathf.Abs(error) < 0.002f)
			return;

		Vector2 center = GetCenter();
		float push = error * strength;

		for (int i = 0; i < pointCount; i++)
		{
			Vector2 outward = points[i].position - center;
			float mag = outward.magnitude;
			if (mag < 0.001f)
				continue;
			points[i].AddForce(outward / mag * push, ForceMode2D.Force);
		}
	}

	void ApplyShapeRestore()
	{
		if (shapeSpringK <= 0f)
			return;

		// Follow current (dented) rest. Return speed comes from SlowRecoverRestShape, not here.
		float mul = pressActiveCount > 0 ? pressedShapeMul : releaseShapeMul;
		float k = shapeSpringK * mul;
		float d = shapeDamp * mul;
		if (k <= 0.001f)
			return;

		Vector2 center = GetCenter();
		float bodyAngle = EstimateBodyAngle(center);
		float cos = Mathf.Cos(bodyAngle);
		float sin = Mathf.Sin(bodyAngle);

		for (int i = 0; i < pointCount; i++)
		{
			Vector2 rotated = new Vector2(
				restOffsets[i].x * cos - restOffsets[i].y * sin,
				restOffsets[i].x * sin + restOffsets[i].y * cos);

			Vector2 target = center + rotated;
			Vector2 pos = points[i].position;
			Vector2 vel = points[i].linearVelocity;
			Vector2 force = (target - pos) * k - vel * d;
			points[i].AddForce(force, ForceMode2D.Force);
		}
	}

	void ApplyPressure()
	{
		if (pressure <= 0f)
			return;

		float p = pressActiveCount > 0 ? pressure * 0.4f : pressure * 0.35f;
		Vector2 center = GetCenter();
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 outward = points[i].position - center;
			float mag = outward.magnitude;
			if (mag < 0.001f)
				continue;
			points[i].AddForce(outward / mag * p, ForceMode2D.Force);
		}
	}

	void UpdateStretchStiffen()
	{
		if (!stretchStiffen)
			return;

		for (int i = 0; i < edgeJoints.Length; i++)
		{
			SpringJoint2D joint = edgeJoints[i];
			if (joint == null || joint.connectedBody == null)
				continue;

			float dist = Vector2.Distance(points[i].position, joint.connectedBody.position);
			float ratio = 1f - Mathf.Abs(dist - edgeRestLengths[i]) / stretchChangeMax;
			if (ratio < 0.05f)
				ratio = 0.05f;

			joint.frequency = Mathf.Min(edgeFrequency / (ratio * ratio * ratio), maxEdgeFrequency);
		}
	}

	/// <summary>
	/// Prevent self-folding: clamp radius, edge length, and winding order.
	/// </summary>
	void EnforceTopology()
	{
		Vector2 center = GetCenter();
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 pos = points[i].position;
			Vector2 fromCenter = pos - center;
			float mag = fromCenter.magnitude;
			if (mag < 0.0001f)
			{
				fromCenter = restOffsets[i].normalized;
				mag = 0.0001f;
			}

			float minR = restRadii[i] * minRadiusFactor;
			float maxR = restRadii[i] * maxRadiusFactor;

			if (mag < minR)
			{
				pos = center + fromCenter / mag * minR;
				points[i].position = pos;
				points[i].linearVelocity *= 0.5f;
			}
			else if (mag > maxR)
			{
				pos = center + fromCenter / mag * maxR;
				points[i].position = pos;
				points[i].linearVelocity *= 0.7f;
			}
		}

		for (int i = 0; i < pointCount; i++)
		{
			int next = (i + 1) % pointCount;
			Vector2 a = points[i].position;
			Vector2 b = points[next].position;
			Vector2 ab = b - a;
			float dist = ab.magnitude;
			float rest = edgeRestLengths[i];
			float maxDist = rest * maxEdgeStretch;
			float minDist = rest * minEdgeFactor;

			if (dist > maxDist && dist > 0.0001f)
			{
				Vector2 mid = (a + b) * 0.5f;
				Vector2 dir = ab / dist;
				float half = maxDist * 0.5f;
				points[i].position = mid - dir * half;
				points[next].position = mid + dir * half;
				points[i].linearVelocity *= 0.75f;
				points[next].linearVelocity *= 0.75f;
			}
			else if (dist < minDist && dist > 0.0001f)
			{
				Vector2 mid = (a + b) * 0.5f;
				Vector2 dir = ab / dist;
				float half = minDist * 0.5f;
				points[i].position = mid - dir * half;
				points[next].position = mid + dir * half;
			}
		}

		if (keepWindingOrder)
			EnforceWindingOrder(center);
	}

	void EnforceWindingOrder(Vector2 center)
	{
		// Expected CCW order. If two neighbors invert angle, nudge them apart angularly.
		for (int i = 0; i < pointCount; i++)
		{
			int next = (i + 1) % pointCount;
			Vector2 a = points[i].position - center;
			Vector2 b = points[next].position - center;
			float cross = a.x * b.y - a.y * b.x;
			if (cross >= 0f)
				continue;

			// Local inversion: push points back toward their rest angular slots.
			float angA = Mathf.Atan2(a.y, a.x);
			float angB = Mathf.Atan2(b.y, b.x);
			float targetA = angA;
			float targetB = angA + (Mathf.PI * 2f) / pointCount;
			float magA = Mathf.Max(a.magnitude, radius * minRadiusFactor);
			float magB = Mathf.Max(b.magnitude, radius * minRadiusFactor);

			float blend = 0.35f;
			float newA = Mathf.LerpAngle(angA * Mathf.Rad2Deg, targetA * Mathf.Rad2Deg, blend) * Mathf.Deg2Rad;
			float newB = Mathf.LerpAngle(angB * Mathf.Rad2Deg, targetB * Mathf.Rad2Deg, blend) * Mathf.Deg2Rad;

			points[i].position = center + new Vector2(Mathf.Cos(newA), Mathf.Sin(newA)) * magA;
			points[next].position = center + new Vector2(Mathf.Cos(newB), Mathf.Sin(newB)) * magB;
			points[i].linearVelocity *= 0.5f;
			points[next].linearVelocity *= 0.5f;
		}
	}

	void UpdateVisual()
	{
		if (mesh == null || meshVerts == null || clayOffset == null)
			return;

		Vector2 center = GetCenter();
		float bodyAngle = EstimateBodyAngle(center);
		float cos = Mathf.Cos(bodyAngle);
		float sin = Mathf.Sin(bodyAngle);

		for (int i = 0; i < pointCount; i++)
		{
			Vector3 world = points[i].position;
			if (outline != null && outline.enabled)
				outline.SetPosition(i, world);
		}

		// Boundary ring: physics rim + elastic squish offset.
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 off = new Vector2(
				clayOffset[i].x * cos - clayOffset[i].y * sin,
				clayOffset[i].x * sin + clayOffset[i].y * cos);
			Vector2 world = points[i].position + off;
			meshVerts[i] = transform.InverseTransformPoint(world);
		}

		// Interior rings follow scaled rim + elastic squish.
		for (int r = 1; r < clayRingCount; r++)
		{
			float s = clayRingScale[r];
			int baseIdx = r * pointCount;
			for (int i = 0; i < pointCount; i++)
			{
				int idx = baseIdx + i;
				Vector2 rimVec = points[i].position - center;
				Vector2 off = new Vector2(
					clayOffset[idx].x * cos - clayOffset[idx].y * sin,
					clayOffset[idx].x * sin + clayOffset[idx].y * cos);
				Vector2 world = center + rimVec * s + off;
				meshVerts[idx] = transform.InverseTransformPoint(world);
			}
		}

		Vector2 centerOff = new Vector2(
			clayOffset[clayCenterIndex].x * cos - clayOffset[clayCenterIndex].y * sin,
			clayOffset[clayCenterIndex].x * sin + clayOffset[clayCenterIndex].y * cos);
		meshVerts[clayCenterIndex] = transform.InverseTransformPoint(center + centerOff);

		mesh.Clear();
		mesh.vertices = meshVerts;
		mesh.uv = meshUv;
		mesh.triangles = meshTris;
		mesh.RecalculateBounds();
	}

	public Vector2 GetCenter()
	{
		Vector2 c = Vector2.zero;
		for (int i = 0; i < points.Length; i++)
			c += points[i].position;
		return c / points.Length;
	}

	float ComputeArea()
	{
		float area = 0f;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 a = points[i].position;
			Vector2 b = points[(i + 1) % pointCount].position;
			area += a.x * b.y - b.x * a.y;
		}
		return Mathf.Abs(area) * 0.5f;
	}

	float EstimateBodyAngle(Vector2 center)
	{
		float angleSum = 0f;
		int used = 0;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 cur = points[i].position - center;
			if (cur.sqrMagnitude < 0.0001f || restOffsets[i].sqrMagnitude < 0.0001f)
				continue;

			angleSum += Mathf.Atan2(cur.y, cur.x) - Mathf.Atan2(restOffsets[i].y, restOffsets[i].x);
			used++;
		}

		return used > 0 ? angleSum / used : 0f;
	}

	public bool IsNearBody(Vector2 worldPos, float extraRadius)
	{
		if (!built)
			return false;

		if (ContainsWorldPoint(worldPos))
			return true;

		float best = float.MaxValue;
		for (int i = 0; i < points.Length; i++)
		{
			Vector2 a = points[i].position;
			Vector2 b = points[(i + 1) % points.Length].position;
			float d = DistancePointSegment(worldPos, a, b);
			if (d < best) best = d;
		}
		return best <= extraRadius;
	}

	public bool ContainsWorldPoint(Vector2 worldPos)
	{
		if (!built || points == null || points.Length < 3)
			return false;

		bool inside = false;
		for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
		{
			Vector2 pi = points[i].position;
			Vector2 pj = points[j].position;
			bool intersect = ((pi.y > worldPos.y) != (pj.y > worldPos.y)) &&
				(worldPos.x < (pj.x - pi.x) * (worldPos.y - pi.y) / (pj.y - pi.y + 0.000001f) + pi.x);
			if (intersect)
				inside = !inside;
		}
		return inside;
	}

	public Rigidbody2D FindNearestPoint(Vector2 worldPos, float maxDist)
	{
		int index;
		return FindNearestPoint(worldPos, maxDist, out index);
	}

	public Rigidbody2D FindNearestPoint(Vector2 worldPos, float maxDist, out int index)
	{
		index = -1;
		if (!built)
			return null;

		Rigidbody2D best = null;
		float bestDist = maxDist;
		for (int i = 0; i < points.Length; i++)
		{
			float d = Vector2.Distance(worldPos, points[i].position);
			if (d < bestDist)
			{
				bestDist = d;
				best = points[i];
				index = i;
			}
		}
		return best;
	}

	public Rigidbody2D FindNearestPointAny(Vector2 worldPos, out int index)
	{
		index = -1;
		if (!built)
			return null;

		Rigidbody2D best = null;
		float bestDist = float.MaxValue;
		for (int i = 0; i < points.Length; i++)
		{
			float d = Vector2.Distance(worldPos, points[i].position);
			if (d < bestDist)
			{
				bestDist = d;
				best = points[i];
				index = i;
			}
		}
		return best;
	}

	public Rigidbody2D GetPoint(int index)
	{
		if (!built || index < 0 || index >= points.Length)
			return null;
		return points[index];
	}

	void ClearChildren()
	{
		for (int i = transform.childCount - 1; i >= 0; i--)
		{
			Transform child = transform.GetChild(i);
			if (Application.isPlaying)
				Destroy(child.gameObject);
			else
				DestroyImmediate(child.gameObject);
		}

		if (mesh != null)
		{
			if (Application.isPlaying)
				Destroy(mesh);
			else
				DestroyImmediate(mesh);
			mesh = null;
		}

		if (fillMat != null)
		{
			if (Application.isPlaying)
				Destroy(fillMat);
			else
				DestroyImmediate(fillMat);
			fillMat = null;
		}

		built = false;
		points = null;
		restUvs = null;
		clayRest = null;
		clayOffset = null;
		clayTarget = null;
		clayRingScale = null;
		clayVertCount = 0;
		for (int i = 0; i < activePresses.Length; i++)
			activePresses[i].active = false;
	}

	static Material CreateSpriteMaterial(Color color, Texture tex)
	{
		Shader shader = Shader.Find("Sprites/Default");
		if (shader == null)
			shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
		if (shader == null)
			shader = Shader.Find("Unlit/Color");

		Material mat = new Material(shader);
		mat.color = color;
		if (tex != null)
			mat.mainTexture = tex;
		return mat;
	}

	float SignedArea(List<Vector2> shape)
	{
		float area = 0f;
		for (int i = 0; i < shape.Count; i++)
		{
			Vector2 a = shape[i];
			Vector2 b = shape[(i + 1) % shape.Count];
			area += a.x * b.y - b.x * a.y;
		}
		return area * 0.5f;
	}

	void EnsureCounterClockwise(List<Vector2> shape)
	{
		if (SignedArea(shape) < 0f)
			shape.Reverse();
	}

	int[] TriangulateRestShape()
	{
		List<int> indices = new List<int>();
		List<int> verts = new List<int>(pointCount);
		for (int i = 0; i < pointCount; i++)
			verts.Add(i);

		int guard = 0;
		while (verts.Count > 3 && guard < 1024)
		{
			guard++;
			bool earFound = false;
			for (int i = 0; i < verts.Count; i++)
			{
				int iPrev = verts[(i - 1 + verts.Count) % verts.Count];
				int iCurr = verts[i];
				int iNext = verts[(i + 1) % verts.Count];

				Vector2 a = restOffsets[iPrev];
				Vector2 b = restOffsets[iCurr];
				Vector2 c = restOffsets[iNext];

				if (!IsConvex(a, b, c))
					continue;

				bool hasPointInside = false;
				for (int j = 0; j < verts.Count; j++)
				{
					int vi = verts[j];
					if (vi == iPrev || vi == iCurr || vi == iNext)
						continue;
					if (PointInTriangle(restOffsets[vi], a, b, c))
					{
						hasPointInside = true;
						break;
					}
				}

				if (hasPointInside)
					continue;

				indices.Add(iPrev);
				indices.Add(iCurr);
				indices.Add(iNext);
				verts.RemoveAt(i);
				earFound = true;
				break;
			}

			if (!earFound)
				break;
		}

		if (verts.Count == 3)
		{
			indices.Add(verts[0]);
			indices.Add(verts[1]);
			indices.Add(verts[2]);
		}

		if (indices.Count < 3)
		{
			indices.Clear();
			for (int i = 1; i < pointCount - 1; i++)
			{
				indices.Add(0);
				indices.Add(i);
				indices.Add(i + 1);
			}
		}

		return indices.ToArray();
	}

	bool IsConvex(Vector2 a, Vector2 b, Vector2 c)
	{
		Vector2 ab = b - a;
		Vector2 bc = c - b;
		return (ab.x * bc.y - ab.y * bc.x) > 0f;
	}

	bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
	{
		float s1 = Sign(p, a, b);
		float s2 = Sign(p, b, c);
		float s3 = Sign(p, c, a);
		bool hasNeg = (s1 < 0f) || (s2 < 0f) || (s3 < 0f);
		bool hasPos = (s1 > 0f) || (s2 > 0f) || (s3 > 0f);
		return !(hasNeg && hasPos);
	}

	float Sign(Vector2 p1, Vector2 p2, Vector2 p3)
	{
		return (p1.x - p3.x) * (p2.y - p3.y) - (p2.x - p3.x) * (p1.y - p3.y);
	}

	float DistancePointSegment(Vector2 p, Vector2 a, Vector2 b)
	{
		Vector2 ab = b - a;
		float len2 = ab.sqrMagnitude;
		if (len2 < 0.000001f)
			return Vector2.Distance(p, a);
		float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
		return Vector2.Distance(p, a + ab * t);
	}

	float EstimateRadiusFromRest()
	{
		if (restRadii == null || restRadii.Length == 0)
			return radius;
		float sum = 0f;
		for (int i = 0; i < restRadii.Length; i++)
			sum += restRadii[i];
		return sum / restRadii.Length;
	}
}
