using System.Collections.Generic;
using UnityEngine;

public class SquishySoftBody : MonoBehaviour
{
	public enum SquishyProfile { Squishy, Slime }

	[Header("Profile")]
	[SerializeField] SquishyProfile profile = SquishyProfile.Squishy;

	[Header("Shape")]
	[SerializeField] int pointCount = 32;
	[SerializeField] float radius = 1.2f;
	[SerializeField] bool useSpritePhysicsShape = true;
	[SerializeField] bool useRuntimeAlphaShape = true;
	[SerializeField, Range(0.01f, 0.99f)] float alphaThreshold = 0.12f;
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

	[Header("Stretch stiffen")]
	[SerializeField] bool stretchStiffen = true;
	[SerializeField] float stretchChangeMax = 0.4f;
	[SerializeField] float maxEdgeFrequency = 18f;

	[Header("Shape restore / volume")]
	[SerializeField] float shapeSpringK = 25f;
	[SerializeField] float shapeDamp = 15f;
	[SerializeField] float pressure = 0.5f;
	[SerializeField] float areaConstraintStrength = 8f;
	[SerializeField] float pressedShapeMul = 0.45f;
	[SerializeField] float releaseShapeMul = 0.55f;

	[Header("Squish (elastic compress + bulge)")]
	[SerializeField] float squishCompress = 0.35f;
	[SerializeField] float squishBulge = 0f;
	[SerializeField] float squishFollow = 22f;
	[SerializeField] float maxSquish = 0.4f;
	[SerializeField] float rimPull = 1.05f;
	[SerializeField] float releaseDelay = 0.02f;
	[SerializeField] float recoverySpeed = 15f;
	[SerializeField] float surfaceTensionK = 3f;
	[SerializeField] float densifyMax = 2f;
	[SerializeField] float shearK = 5f;
	[SerializeField] int clayInteriorRings = 5;

	[Header("Anti fold / intersection")]
	[SerializeField] float minRadiusFactor = 0.5f;
	[SerializeField] float maxRadiusFactor = 1.55f;
	[SerializeField] float maxEdgeStretch = 1.15f;
	[SerializeField] float minEdgeFactor = 0.7f;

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
	float restPerimeter;
	int pressActiveCount;
	float releaseTimer;
	float shapeScale = 1f;
	Vector2 shapeCenterLocal;
	Vector2[] initialRestOffsets;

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
		pressure = newPressure;
		ApplyProfile();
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
		if (built) ApplySpriteToMaterial();
	}

	void Start()
	{
		ApplyProfile();
		if (!built) Build();
	}

	void OnValidate() { ApplyProfile(); }

	void ApplyProfile()
	{
		if (profile == SquishyProfile.Squishy)
		{
			shapeSpringK = 25f; shapeDamp = 15f;
			edgeFrequency = 16f; edgeDamping = 0.95f;
			areaConstraintStrength = 8f;
			squishCompress = 0.25f; maxSquish = 0.25f;
			releaseDelay = 0.02f; recoverySpeed = 15f;
			maxEdgeStretch = 1.15f; minEdgeFactor = 0.7f;
		}
		else
		{
			shapeSpringK = 18f; shapeDamp = 5f;
			edgeFrequency = 7f; edgeDamping = 0.75f;
			areaConstraintStrength = 4f;
			squishCompress = 0.55f; maxSquish = 0.65f;
			releaseDelay = 0.15f; recoverySpeed = 3f;
			maxEdgeStretch = 1.5f; minEdgeFactor = 0.4f;
		}

		if (built && edgeJoints != null)
		{
			for (int i = 0; i < edgeJoints.Length; i++)
			{
				SpringJoint2D j = edgeJoints[i];
				if (j == null) continue;
				j.frequency = edgeFrequency;
				j.dampingRatio = edgeDamping;
			}
		}
	}

	void OnDestroy()
	{
		if (mesh != null) Destroy(mesh);
		if (fillMat != null) Destroy(fillMat);
	}

	[ContextMenu("Rebuild")]
	public void Build()
	{
		ClearChildren();
		ApplyProfile();

		pointCount = Mathf.Clamp(pointCount, 8, 64);
		List<Vector2> shape = BuildLocalShape();
		if (shape == null || shape.Count < 3) shape = BuildCircleShape();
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
			rb.gravityScale = 0f;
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
		restPerimeter = ComputePerimeter();
		RefreshEdgeRestFromOffsets();
		initialRestOffsets = new Vector2[pointCount];
		for (int i = 0; i < pointCount; i++) initialRestOffsets[i] = restOffsets[i];
		radius = EstimateRadiusFromRest();
		releaseTimer = 0f;
		built = true;
	}

	List<Vector2> BuildLocalShape()
	{
		restUvs = null;
		if (pointCount > 20) alphaScanStep = 1;
		if (sourceSprite == null) return BuildCircleShape();

		if (useSpritePhysicsShape)
		{
			List<Vector2> biggest = null;
			int shapeCount = sourceSprite.GetPhysicsShapeCount();
			for (int i = 0; i < shapeCount; i++)
			{
				List<Vector2> shape = new List<Vector2>();
				sourceSprite.GetPhysicsShape(i, shape);
				if (shape == null || shape.Count < 3) continue;
				if (biggest == null || Mathf.Abs(SignedArea(shape)) > Mathf.Abs(SignedArea(biggest))) biggest = shape;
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
			List<Vector2> alphaShape; List<Vector2> alphaUvs;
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
		localPoints = null; uvs = null;
		if (sourceSprite == null || sourceSprite.texture == null) return false;
		Texture2D tex = sourceSprite.texture;
		if (!tex.isReadable) return false;

		Rect tr = sourceSprite.textureRect;
		int minX = Mathf.FloorToInt(tr.xMin); int minY = Mathf.FloorToInt(tr.yMin);
		int maxX = Mathf.CeilToInt(tr.xMax) - 1; int maxY = Mathf.CeilToInt(tr.yMax) - 1;
		int step = Mathf.Max(1, alphaScanStep);

		int startX = -1; int startY = -1;
		for (int y = minY; y <= maxY && startX < 0; y += step)
		{
			for (int x = minX; x <= maxX; x += step)
			{
				if (!IsAlphaSolid(tex, x, y, alphaThreshold)) continue;
				if (!IsAlphaSolid(tex, x - step, y, alphaThreshold)) { startX = x; startY = y; break; }
			}
		}
		if (startX < 0) return false;

		List<Vector2Int> contourPx = TraceMooreContour(tex, startX, startY, minX, minY, maxX, maxY, step);
		if (contourPx == null || contourPx.Count < 8) return false;

		localPoints = new List<Vector2>(contourPx.Count);
		uvs = new List<Vector2>(contourPx.Count);
		float ppu = sourceSprite.pixelsPerUnit; Vector2 pivot = sourceSprite.pivot;

		for (int i = 0; i < contourPx.Count; i++)
		{
			int x = contourPx[i].x; int y = contourPx[i].y;
			float lx = (x - tr.x - pivot.x) / ppu; float ly = (y - tr.y - pivot.y) / ppu;
			localPoints.Add(new Vector2(lx, ly));
			uvs.Add(new Vector2((x + 0.5f) / tex.width, (y + 0.5f) / tex.height));
		}

		if (SignedArea(localPoints) < 0f) { localPoints.Reverse(); uvs.Reverse(); }
		return localPoints.Count >= 8;
	}

	List<Vector2Int> TraceMooreContour(Texture2D tex, int startX, int startY, int minX, int minY, int maxX, int maxY, int step)
	{
		int[] dx = { step, step, 0, -step, -step, -step, 0, step };
		int[] dy = { 0, -step, -step, -step, 0, step, step, step };
		List<Vector2Int> contour = new List<Vector2Int>(256);
		int x = startX; int y = startY; int dir = 0; int guard = 0; const int maxGuard = 8192;
		do
		{
			contour.Add(new Vector2Int(x, y));
			bool moved = false; int startDir = (dir + 6) % 8;
			for (int i = 0; i < 8; i++)
			{
				int nd = (startDir + i) % 8; int nx = x + dx[nd]; int ny = y + dy[nd];
				if (nx < minX || ny < minY || nx > maxX || ny > maxY) continue;
				if (!IsAlphaSolid(tex, nx, ny, alphaThreshold)) continue;
				x = nx; y = ny; dir = nd; moved = true; break;
			}
			if (!moved) break; guard++; if (guard > maxGuard) break;
			if (x == startX && y == startY && contour.Count >= 8) break;
		} while (true);
		if (contour.Count > 2 && contour[0] == contour[contour.Count - 1]) contour.RemoveAt(contour.Count - 1);
		return contour.Count >= 8 ? contour : null;
	}

	bool IsAlphaSolid(Texture2D tex, int x, int y, float threshold)
	{
		if (x < 0 || y < 0 || x >= tex.width || y >= tex.height) return false;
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
		shapeCenterLocal = Vector2.zero; shapeScale = 1f;
		return shape;
	}

	List<Vector2> FitShapeKeepAspect(List<Vector2> shape)
	{
		Vector2 min = shape[0]; Vector2 max = shape[0];
		for (int i = 1; i < shape.Count; i++) { min = Vector2.Min(min, shape[i]); max = Vector2.Max(max, shape[i]); }
		shapeCenterLocal = (min + max) * 0.5f;
		Vector2 size = max - min; float maxDim = Mathf.Max(size.x, size.y);
		if (maxDim < 0.0001f) maxDim = 1f;
		shapeScale = (radius * 2f) / maxDim;
		List<Vector2> result = new List<Vector2>(shape.Count);
		for (int i = 0; i < shape.Count; i++) result.Add((shape[i] - shapeCenterLocal) * shapeScale);
		EnsureCounterClockwise(result);
		return result;
	}

	Vector2[] BuildUvsFromLocalPoints(List<Vector2> fittedLocal)
	{
		Vector2[] uvs = new Vector2[fittedLocal.Count];
		if (sourceSprite == null || sourceSprite.texture == null)
		{
			for (int i = 0; i < fittedLocal.Count; i++) uvs[i] = new Vector2(0.5f, 0.5f);
			return uvs;
		}
		Texture2D tex = sourceSprite.texture; Rect tr = sourceSprite.textureRect;
		float ppu = sourceSprite.pixelsPerUnit; Vector2 pivot = sourceSprite.pivot;

		for (int i = 0; i < fittedLocal.Count; i++)
		{
			Vector2 unscaled = fittedLocal[i] / shapeScale + shapeCenterLocal;
			float px = unscaled.x * ppu + pivot.x + tr.x; float py = unscaled.y * ppu + pivot.y + tr.y;
			uvs[i] = new Vector2(px / tex.width, py / tex.height);
		}
		return uvs;
	}

	Vector2[] ResampleUvsWithPolygon(List<Vector2> srcPoly, IList<Vector2> srcUvs, List<Vector2> dstPoly)
	{
		Vector2[] result = new Vector2[dstPoly.Count];
		if (srcPoly == null || srcUvs == null || srcPoly.Count == 0)
		{
			for (int i = 0; i < result.Length; i++) result[i] = new Vector2(0.5f, 0.5f);
			return result;
		}
		float srcPerim = 0f; float[] srcCum = new float[srcPoly.Count + 1];
		for (int i = 0; i < srcPoly.Count; i++)
		{
			srcCum[i] = srcPerim; srcPerim += Vector2.Distance(srcPoly[i], srcPoly[(i + 1) % srcPoly.Count]);
		}
		srcCum[srcPoly.Count] = srcPerim;
		if (srcPerim < 0.0001f)
		{
			for (int i = 0; i < result.Length; i++) result[i] = srcUvs[0];
			return result;
		}
		float dstPerim = 0f; float[] dstCum = new float[dstPoly.Count];
		for (int i = 0; i < dstPoly.Count; i++)
		{
			dstCum[i] = dstPerim; dstPerim += Vector2.Distance(dstPoly[i], dstPoly[(i + 1) % dstPoly.Count]);
		}
		for (int i = 0; i < dstPoly.Count; i++)
		{
			float t = (dstCum[i] / Mathf.Max(dstPerim, 0.0001f)) * srcPerim;
			int seg = 0; while (seg < srcPoly.Count - 1 && srcCum[seg + 1] < t) seg++;
			float segLen = Mathf.Max(0.0001f, srcCum[seg + 1] - srcCum[seg]);
			float lt = Mathf.Clamp01((t - srcCum[seg]) / segLen);
			int i0 = seg % srcUvs.Count; int i1 = (seg + 1) % srcUvs.Count;
			result[i] = Vector2.Lerp(srcUvs[i0], srcUvs[i1], lt);
		}
		return result;
	}

	List<Vector2> ResamplePolygonKeepUvs(List<Vector2> shape, int targetCount)
	{
		List<Vector2> resampled = ResamplePolygon(shape, targetCount);
		if (restUvs != null && restUvs.Length == shape.Count) restUvs = ResampleUvsWithPolygon(shape, restUvs, resampled);
		else restUvs = BuildUvsFromLocalPoints(resampled);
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
			Vector2 a = shape[i]; Vector2 b = shape[(i + 1) % shape.Count];
			perimeter += Vector2.Distance(a, b);
		}
		if (perimeter < 0.0001f) return shape;

		float step = perimeter / targetCount; float accumulated = 0f;
		List<Vector2> sampled = new List<Vector2>(targetCount);
		sampled.Add(shape[0]); float nextSample = step;

		for (int i = 0; i < shape.Count; i++)
		{
			Vector2 a = shape[i]; Vector2 b = shape[(i + 1) % shape.Count];
			float seg = Vector2.Distance(a, b);
			while (accumulated + seg >= nextSample && sampled.Count < targetCount)
			{
				float t = (nextSample - accumulated) / seg;
				Vector2 p = Vector2.Lerp(a, b, t);
				if (sampled.Count > 0 && Vector2.Distance(p, sampled[sampled.Count - 1]) < 0.01f)
				{
					nextSample += step * 0.5f; continue;
				}
				sampled.Add(p); nextSample += step;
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
			float dist = Vector2.Distance(points[i].position, points[next].position);
			joint.distance = Mathf.Max(0.05f, dist);
			joint.frequency = edgeFrequency; joint.dampingRatio = edgeDamping; joint.enableCollision = false;
			edgeJoints[i] = joint; edgeRestLengths[i] = joint.distance;
		}
	}

	void BuildCrossSprings()
	{
		if (connectSkipOne)
		{
			for (int i = 0; i < pointCount; i++)
			{
				int next = (i + 2) % pointCount;
				if (next <= i) continue;
				SpringJoint2D joint = points[i].gameObject.AddComponent<SpringJoint2D>();
				joint.connectedBody = points[next]; joint.autoConfigureDistance = false;
				joint.distance = Vector2.Distance(points[i].position, points[next].position);
				joint.frequency = crossFrequency; joint.dampingRatio = crossDamping; joint.enableCollision = false;
			}
		}
		if (connectDiameter && pointCount >= 8)
		{
			int half = pointCount / 2;
			for (int i = 0; i < half; i++)
			{
				SpringJoint2D joint = points[i].gameObject.AddComponent<SpringJoint2D>();
				joint.connectedBody = points[i + half]; joint.autoConfigureDistance = false;
				joint.distance = Vector2.Distance(points[i].position, points[i + half].position);
				joint.frequency = crossFrequency * 0.9f; joint.dampingRatio = crossDamping; joint.enableCollision = false;
			}
		}
	}

	void BuildVisual()
	{
		GameObject outlineGo = new GameObject("Outline");
		outlineGo.transform.SetParent(transform, false);
		outline = outlineGo.AddComponent<LineRenderer>();
		outline.useWorldSpace = true; outline.loop = true;
		outline.widthMultiplier = outlineWidth; outline.positionCount = pointCount * 3;
		outline.material = CreateSpriteMaterial(outlineColor, null);
		outline.startColor = outlineColor; outline.endColor = outlineColor;
		outline.sortingOrder = 2; outline.numCornerVertices = 12; outline.numCapVertices = 8;
		outline.enabled = showOutline;

		GameObject fillGo = new GameObject("Fill");
		fillGo.transform.SetParent(transform, false);
		meshFilter = fillGo.AddComponent<MeshFilter>();
		meshRenderer = fillGo.AddComponent<MeshRenderer>();
		fillMat = CreateSpriteMaterial(fillColor, null);
		meshRenderer.sharedMaterial = fillMat; meshRenderer.sortingOrder = 1;

		mesh = new Mesh(); mesh.name = "SquishyClayFill"; meshFilter.sharedMesh = mesh;
		BuildClayLattice(); ApplySpriteToMaterial();
	}

	void BuildClayLattice()
	{
		clayRingCount = Mathf.Clamp(clayInteriorRings, 2, 8) + 1;
		clayRingScale = new float[clayRingCount];
		clayRingScale[0] = 1f; clayRingScale[1] = 0.93f;
		for (int r = 2; r < clayRingCount; r++) clayRingScale[r] = 1f - ((r - 1) / (float)(clayRingCount - 1));

		clayVertCount = pointCount * clayRingCount + 1;
		clayCenterIndex = clayVertCount - 1;
		clayRest = new Vector2[clayVertCount]; clayOffset = new Vector2[clayVertCount]; clayTarget = new Vector2[clayVertCount];
		meshVerts = new Vector3[clayVertCount]; meshUv = new Vector2[clayVertCount];

		if (restUvs == null || restUvs.Length != pointCount) restUvs = BuildUvsFromLocalPoints(new List<Vector2>(restOffsets));

		for (int r = 0; r < clayRingCount; r++)
		{
			float s = clayRingScale[r];
			for (int i = 0; i < pointCount; i++)
			{
				int idx = r * pointCount + i;
				clayRest[idx] = restOffsets[i] * s;
				clayOffset[idx] = Vector2.zero; clayTarget[idx] = Vector2.zero;
				// Planar UV from rest position — avoids radial pinch toward centerUv.
				meshUv[idx] = UvFromLocalPoint(clayRest[idx]);
			}
		}
		clayRest[clayCenterIndex] = Vector2.zero;
		clayOffset[clayCenterIndex] = Vector2.zero; clayTarget[clayCenterIndex] = Vector2.zero;
		meshUv[clayCenterIndex] = UvFromLocalPoint(Vector2.zero);

		meshTris = BuildClayTriangles();
	}

	Vector2 UvFromLocalPoint(Vector2 localFitted)
	{
		if (sourceSprite == null || sourceSprite.texture == null)
			return ApplyUvAdjust(new Vector2(0.5f, 0.5f));

		float scale = Mathf.Abs(shapeScale) > 0.0001f ? shapeScale : 1f;
		Texture2D tex = sourceSprite.texture;
		Rect tr = sourceSprite.textureRect;
		float ppu = sourceSprite.pixelsPerUnit;
		Vector2 pivot = sourceSprite.pivot;

		Vector2 unscaled = localFitted / scale + shapeCenterLocal;
		float px = unscaled.x * ppu + pivot.x + tr.x;
		float py = unscaled.y * ppu + pivot.y + tr.y;
		return ApplyUvAdjust(new Vector2(px / tex.width, py / tex.height));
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
			int ringA = r * pointCount; int ringB = (r + 1) * pointCount;
			for (int i = 0; i < pointCount; i++)
			{
				int i1 = (i + 1) % pointCount;
				indices.Add(ringA + i); indices.Add(ringA + i1); indices.Add(ringB + i1);
				indices.Add(ringA + i); indices.Add(ringB + i1); indices.Add(ringB + i);
			}
		}
		int inner = (clayRingCount - 1) * pointCount;
		for (int i = 0; i < pointCount; i++)
		{
			int i1 = (i + 1) % pointCount;
			indices.Add(inner + i); indices.Add(inner + i1); indices.Add(clayCenterIndex);
		}
		return indices.ToArray();
	}

	void BuildUvs()
	{
		if (meshUv == null || clayVertCount <= 0 || restOffsets == null || clayRest == null) return;
		int n = restOffsets.Length;
		if (n <= 0 || meshUv.Length < n * Mathf.Max(1, clayRingCount) + 1) return;
		if (restUvs == null || restUvs.Length != n) restUvs = BuildUvsFromLocalPoints(new List<Vector2>(restOffsets));

		for (int i = 0; i < clayVertCount - 1; i++)
			meshUv[i] = UvFromLocalPoint(clayRest[i]);
		meshUv[clayCenterIndex] = UvFromLocalPoint(Vector2.zero);
	}

	void ApplySpriteToMaterial()
	{
		if (fillMat == null) return;
		if (sourceSprite != null && sourceSprite.texture != null)
		{
			fillMat.mainTexture = sourceSprite.texture; fillMat.color = fillColor;
			BuildUvs(); if (mesh != null && meshUv != null) mesh.uv = meshUv;
		}
		else { fillMat.mainTexture = null; fillMat.color = fillColor; }
	}

	public void SetPress(int slot, Vector2 worldPos, float strength, float radiusOverride = -1f)
	{
		if (!built || slot < 0 || slot >= activePresses.Length) return;
		if (strength <= 0.001f) { activePresses[slot].active = false; return; }
		activePresses[slot].active = true; activePresses[slot].worldPos = worldPos;
		activePresses[slot].strength = strength; activePresses[slot].radius = radiusOverride > 0f ? radiusOverride : pressRadius;
	}

	public void ClearPress(int slot)
	{
		if (slot < 0 || slot >= activePresses.Length) return;
		activePresses[slot].active = false;
	}

	void FixedUpdate()
	{
		if (!built) return;
		pressActiveCount = 0;
		for (int i = 0; i < activePresses.Length; i++) if (activePresses[i].active) pressActiveCount++;

		UpdateElasticSquish();
		ApplyAreaConstraint(); ApplyShapeRestore(); ApplyPressure();
		ApplySurfaceTension(); UpdateStretchStiffen(); EnforceTopology();
	}

	void LateUpdate() { if (built) UpdateVisual(); }

	public void ApplyDentImpulse(Vector2 worldPos, float strength, float radiusOverride = -1f)
	{
		if (!built || clayOffset == null) return;
		PressSample sample = new PressSample { active = true, worldPos = worldPos, strength = Mathf.Max(0.1f, strength), radius = radiusOverride > 0f ? radiusOverride : pressRadius };
		ClearClayTargets(); AccumulateSquishTarget(sample); ClampClayTargets();
		float snap = 0.85f;
		for (int i = 0; i < clayVertCount; i++) clayOffset[i] = Vector2.Lerp(clayOffset[i], clayTarget[i], snap);
		ClampClayOffsets();
	}

	void UpdateElasticSquish()
	{
		if (clayOffset == null || clayTarget == null) return;
		ClearClayTargets();
		float dt = Time.fixedDeltaTime;
		if (pressActiveCount > 0)
		{
			releaseTimer = 0f;
			for (int p = 0; p < activePresses.Length; p++)
			{
				if (!activePresses[p].active) continue;
				AccumulateSquishTarget(activePresses[p]);
			}
			ClampClayTargets();
			float rate = Mathf.Clamp01(squishFollow * dt);
			for (int i = 0; i < clayVertCount; i++) clayOffset[i] = Vector2.Lerp(clayOffset[i], clayTarget[i], rate);
			ClampClayOffsets();
		}
		else
		{
			releaseTimer += dt;
			if (releaseTimer >= releaseDelay)
			{
				float rate = Mathf.Clamp01(recoverySpeed * dt);
				for (int i = 0; i < clayVertCount; i++) clayOffset[i] = Vector2.Lerp(clayOffset[i], Vector2.zero, rate);
			}
		}
	}

	void ClearClayTargets() { for (int i = 0; i < clayVertCount; i++) clayTarget[i] = Vector2.zero; }

	void AccumulateSquishTarget(PressSample sample)
	{
		Vector2 center = GetCenter();
		float bodyAngle = EstimateBodyAngle(center);
		float cos = Mathf.Cos(-bodyAngle); float sin = Mathf.Sin(-bodyAngle);
		Vector2 pressLocal = sample.worldPos - center;
		pressLocal = new Vector2(pressLocal.x * cos - pressLocal.y * sin, pressLocal.x * sin + pressLocal.y * cos);

		float r = Mathf.Max(0.2f, sample.radius); float rMid = r * 1.6f;
		float strength = Mathf.Clamp(sample.strength, 0.1f, 2f);

		for (int i = 0; i < clayVertCount; i++)
		{
			Vector2 rest = clayRest[i];
			float dist = Vector2.Distance(rest, pressLocal);
			if (dist > rMid) continue;

			Vector2 radial = rest - pressLocal;
			if (radial.sqrMagnitude < 0.000001f) radial = rest.sqrMagnitude > 0.000001f ? rest.normalized : Vector2.right;
			else radial.Normalize();

			Vector2 target = Vector2.zero;
			if (dist <= r)
			{
				float t = 1f - dist / r; float w = t * t * (3f - 2f * t);
				Vector2 toPress = pressLocal - rest;
				if (toPress.sqrMagnitude > 0.000001f) toPress.Normalize();
				else toPress = -radial;

				target = toPress * (squishCompress * w * strength * maxSquish);
				if (squishBulge > 0.001f && t < 0.55f)
				{
					float edge = 1f - t / 0.55f; float ring = 4f * w * (1f - w);
					target += radial * (squishBulge * ring * edge * strength * maxSquish);
				}
			}
			else
			{
				float t = (dist - r) / Mathf.Max(0.001f, rMid - r);
				target = -radial * (rimPull * Mathf.Sin(t * Mathf.PI) * strength * maxSquish);
			}
			float depthRatio = clayRest[i].magnitude / Mathf.Max(0.1f, radius);
			target *= Mathf.Lerp(0.1f, 1f, depthRatio);
			clayTarget[i] += target;
		}
	}

	void ClampClayTargets()
	{
		float maxSq = maxSquish * maxSquish;
		for (int i = 0; i < clayVertCount; i++)
			if (clayTarget[i].sqrMagnitude > maxSq) clayTarget[i] = clayTarget[i].normalized * maxSquish;
	}

	void ClampClayOffsets()
	{
		float maxMag = maxSquish * 0.8f; float maxSq = maxMag * maxMag;
		for (int i = 0; i < clayVertCount; i++)
			if (clayOffset[i].sqrMagnitude > maxSq) clayOffset[i] = clayOffset[i].normalized * maxMag;
	}

	public void ApplyShearForce(Vector2 worldPos, Vector2 fingerVel, float radiusOverride, float strength)
	{
		if (!built || points == null || shearK <= 0.01f || fingerVel.sqrMagnitude < 0.0001f) return;
		float r = Mathf.Max(0.2f, radiusOverride > 0f ? radiusOverride : pressRadius) * 1.5f;
		float str = Mathf.Clamp(strength, 0.1f, 2f);
		for (int i = 0; i < pointCount; i++)
		{
			float dist = Vector2.Distance(points[i].position, worldPos);
			if (dist > r) continue;
			float falloff = 1f - dist / r; falloff *= falloff;
			points[i].AddForce(fingerVel * (shearK * falloff * str), ForceMode2D.Force);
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

	public void ResetShape()
	{
		if (!built || initialRestOffsets == null) return;
		for (int i = 0; i < pointCount; i++) { restOffsets[i] = initialRestOffsets[i]; restRadii[i] = restOffsets[i].magnitude; }
		restArea = initialRestArea; restPerimeter = ComputePerimeterFromOffsets();
		RefreshEdgeRestFromOffsets(); releaseTimer = 0f;
		if (clayOffset != null) { for (int i = 0; i < clayOffset.Length; i++) { clayOffset[i] = Vector2.zero; clayTarget[i] = Vector2.zero; } }
	}

	void ApplyAreaConstraint()
	{
		if (areaConstraintStrength <= 0f || restArea <= 0.0001f) return;
		float strength = pressActiveCount > 0 ? areaConstraintStrength * 0.4f : areaConstraintStrength * 0.35f;
		float area = ComputeArea();
		float densify = 1f + Mathf.Clamp01((1f - area / restArea) * 5f) * densifyMax;
		strength *= densify;
		float error = (restArea - area) / restArea;
		if (Mathf.Abs(error) < 0.002f) return;
		Vector2 center = GetCenter(); float push = error * strength;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 outward = points[i].position - center; float mag = outward.magnitude;
			if (mag < 0.001f) continue;
			points[i].AddForce(outward / mag * push, ForceMode2D.Force);
		}
	}

	void ApplyShapeRestore()
	{
		if (shapeSpringK <= 0f) return;
		float mul = pressActiveCount > 0 ? pressedShapeMul : releaseShapeMul;
		float k = shapeSpringK * mul; float d = shapeDamp * mul;
		if (k <= 0.001f) return;
		Vector2 center = GetCenter();
		float bodyAngle = EstimateBodyAngle(center);
		float cos = Mathf.Cos(bodyAngle); float sin = Mathf.Sin(bodyAngle);
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 rotated = new Vector2(restOffsets[i].x * cos - restOffsets[i].y * sin, restOffsets[i].x * sin + restOffsets[i].y * cos);
			Vector2 target = center + rotated; Vector2 pos = points[i].position;
			Vector2 vel = points[i].linearVelocity; Vector2 force = (target - pos) * k - vel * d;
			float distToCenter = radius > 0.0001f ? restOffsets[i].magnitude / radius : 1f;
			float coreStiffness = Mathf.Lerp(2.5f, 1f, Mathf.Clamp01(distToCenter));
			points[i].AddForce(force * coreStiffness, ForceMode2D.Force);
		}
	}

	void ApplyPressure()
	{
		if (pressure <= 0f) return;
		float p = pressActiveCount > 0 ? pressure * 0.4f : pressure * 0.35f;
		Vector2 center = GetCenter();
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 outward = points[i].position - center; float mag = outward.magnitude;
			if (mag < 0.001f) continue;
			points[i].AddForce(outward / mag * p, ForceMode2D.Force);
		}
	}

	void ApplySurfaceTension()
	{
		if (surfaceTensionK <= 0.001f || restPerimeter <= 0.0001f || points == null) return;
		float perimeter = ComputePerimeter();
		float tension = (perimeter - restPerimeter) * surfaceTensionK;
		if (Mathf.Abs(tension) < 0.0001f) return;
		for (int i = 0; i < pointCount; i++)
		{
			int prev = (i - 1 + pointCount) % pointCount; int next = (i + 1) % pointCount;
			Vector2 pos = points[i].position; Vector2 mid = (points[prev].position + points[next].position) * 0.5f;
			Vector2 dir = mid - pos; if (dir.sqrMagnitude < 0.000001f) continue;
			dir.Normalize();
			points[i].AddForce(dir * tension, ForceMode2D.Force);
		}
	}

	void UpdateStretchStiffen()
	{
		if (!stretchStiffen) return;
		for (int i = 0; i < edgeJoints.Length; i++)
		{
			SpringJoint2D joint = edgeJoints[i];
			if (joint == null || joint.connectedBody == null) continue;
			float dist = Vector2.Distance(points[i].position, joint.connectedBody.position);
			float ratio = 1f - Mathf.Abs(dist - edgeRestLengths[i]) / stretchChangeMax;
			if (ratio < 0.05f) ratio = 0.05f;
			joint.frequency = Mathf.Min(edgeFrequency / (ratio * ratio * ratio), maxEdgeFrequency);
		}
	}

	void EnforceTopology()
	{
		Vector2 center = GetCenter();
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 pos = points[i].position;
			Vector2 fromCenter = pos - center; float mag = fromCenter.magnitude;
			if (mag < 0.0001f) { fromCenter = restOffsets[i].normalized; mag = 0.0001f; }
			float minR = restRadii[i] * minRadiusFactor;
			float maxR = restRadii[i] * maxRadiusFactor;
			if (mag < minR) { points[i].position = center + fromCenter / mag * minR; points[i].linearVelocity *= 0.5f; }
			else if (mag > maxR) { points[i].position = center + fromCenter / mag * maxR; points[i].linearVelocity *= 0.7f; }
		}

		for (int i = 0; i < pointCount; i++)
		{
			int next = (i + 1) % pointCount;
			Vector2 a = points[i].position; Vector2 b = points[next].position;
			Vector2 ab = b - a; float dist = ab.magnitude;
			float rest = edgeRestLengths[i];
			float maxDist = rest * maxEdgeStretch; float minDist = rest * minEdgeFactor;
			if (dist > maxDist && dist > 0.0001f)
			{
				Vector2 mid = (a + b) * 0.5f; Vector2 dir = ab / dist;
				points[i].position = mid - dir * (maxDist * 0.5f); points[next].position = mid + dir * (maxDist * 0.5f);
				points[i].linearVelocity *= 0.75f; points[next].linearVelocity *= 0.75f;
			}
			else if (dist < minDist && dist > 0.0001f)
			{
				Vector2 mid = (a + b) * 0.5f; Vector2 dir = ab / dist;
				points[i].position = mid - dir * (minDist * 0.5f); points[next].position = mid + dir * (minDist * 0.5f);
			}
		}
	}

	void UpdateVisual()
	{
		if (mesh == null || meshVerts == null || clayOffset == null) return;

		Vector2 center = GetCenter();
		float bodyAngle = EstimateBodyAngle(center);
		float cos = Mathf.Cos(bodyAngle); float sin = Mathf.Sin(bodyAngle);

		// Boundary: physics rim + clay offset.
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 off = new Vector2(clayOffset[i].x * cos - clayOffset[i].y * sin, clayOffset[i].x * sin + clayOffset[i].y * cos);
			Vector2 world = points[i].position + off;
			meshVerts[i] = transform.InverseTransformPoint(world);
		}

		// Interior: uniform scale of live rim toward center (no rest/smooth skew).
		for (int r = 1; r < clayRingCount; r++)
		{
			float s = clayRingScale[r];
			float depth = Mathf.Pow(s, 1.5f);
			int baseIdx = r * pointCount;
			for (int i = 0; i < pointCount; i++)
			{
				int idx = baseIdx + i;
				Vector2 off = new Vector2(clayOffset[idx].x * cos - clayOffset[idx].y * sin, clayOffset[idx].x * sin + clayOffset[idx].y * cos);
				Vector2 world = center + (points[i].position - center) * depth + off * s;
				meshVerts[idx] = transform.InverseTransformPoint(world);
			}
		}

		meshVerts[clayCenterIndex] = transform.InverseTransformPoint(center);
		mesh.Clear(); mesh.vertices = meshVerts; mesh.uv = meshUv; mesh.triangles = meshTris; mesh.RecalculateBounds();

		if (outline != null && outline.enabled)
		{
			int outlineCount = pointCount * 3;
			if (outline.positionCount != outlineCount) outline.positionCount = outlineCount;
			for (int i = 0; i < pointCount; i++)
			{
				int i0 = (i - 1 + pointCount) % pointCount; int i1 = i;
				int i2 = (i + 1) % pointCount; int i3 = (i + 2) % pointCount;
				Vector3 p0 = transform.TransformPoint(meshVerts[i0]); Vector3 p1 = transform.TransformPoint(meshVerts[i1]);
				Vector3 p2 = transform.TransformPoint(meshVerts[i2]); Vector3 p3 = transform.TransformPoint(meshVerts[i3]);
				int baseIdx = i * 3;
				outline.SetPosition(baseIdx, CatmullRom(p0, p1, p2, p3, 0f));
				outline.SetPosition(baseIdx + 1, CatmullRom(p0, p1, p2, p3, 1f / 3f));
				outline.SetPosition(baseIdx + 2, CatmullRom(p0, p1, p2, p3, 2f / 3f));
			}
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
		float area = 0f;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 a = points[i].position; Vector2 b = points[(i + 1) % pointCount].position;
			area += a.x * b.y - b.x * a.y;
		}
		return Mathf.Abs(area) * 0.5f;
	}

	float ComputePerimeter()
	{
		float peri = 0f;
		for (int i = 0; i < pointCount; i++) peri += Vector2.Distance(points[i].position, points[(i + 1) % pointCount].position);
		return peri;
	}

	float ComputePerimeterFromOffsets()
	{
		float peri = 0f;
		for (int i = 0; i < pointCount; i++) peri += Vector2.Distance(restOffsets[i], restOffsets[(i + 1) % pointCount]);
		return peri;
	}

	static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
	{
		float t2 = t * t; float t3 = t2 * t;
		return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
	}

	float EstimateBodyAngle(Vector2 center)
	{
		float angleSum = 0f; int used = 0;
		for (int i = 0; i < pointCount; i++)
		{
			Vector2 cur = points[i].position - center;
			if (cur.sqrMagnitude < 0.0001f || restOffsets[i].sqrMagnitude < 0.0001f) continue;
			angleSum += Mathf.Atan2(cur.y, cur.x) - Mathf.Atan2(restOffsets[i].y, restOffsets[i].x);
			used++;
		}
		return used > 0 ? angleSum / used : 0f;
	}

	public bool IsNearBody(Vector2 worldPos, float extraRadius)
	{
		if (!built) return false;
		if (ContainsWorldPoint(worldPos)) return true;
		float best = float.MaxValue;
		for (int i = 0; i < points.Length; i++)
		{
			Vector2 a = points[i].position; Vector2 b = points[(i + 1) % points.Length].position;
			float d = DistancePointSegment(worldPos, a, b);
			if (d < best) best = d;
		}
		return best <= extraRadius;
	}

	public bool ContainsWorldPoint(Vector2 worldPos)
	{
		if (!built || points == null || points.Length < 3) return false;
		bool inside = false;
		for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
		{
			Vector2 pi = points[i].position; Vector2 pj = points[j].position;
			bool intersect = ((pi.y > worldPos.y) != (pj.y > worldPos.y)) && (worldPos.x < (pj.x - pi.x) * (worldPos.y - pi.y) / (pj.y - pi.y + 0.000001f) + pi.x);
			if (intersect) inside = !inside;
		}
		return inside;
	}

	public Rigidbody2D FindNearestPoint(Vector2 worldPos, float maxDist) { int index; return FindNearestPoint(worldPos, maxDist, out index); }

	public Rigidbody2D FindNearestPoint(Vector2 worldPos, float maxDist, out int index)
	{
		index = -1; if (!built) return null;
		Rigidbody2D best = null; float bestDist = maxDist;
		for (int i = 0; i < points.Length; i++)
		{
			float d = Vector2.Distance(worldPos, points[i].position);
			if (d < bestDist) { bestDist = d; best = points[i]; index = i; }
		}
		return best;
	}

	public Rigidbody2D FindNearestPointAny(Vector2 worldPos, out int index)
	{
		index = -1; if (!built) return null;
		Rigidbody2D best = null; float bestDist = float.MaxValue;
		for (int i = 0; i < points.Length; i++)
		{
			float d = Vector2.Distance(worldPos, points[i].position);
			if (d < bestDist) { bestDist = d; best = points[i]; index = i; }
		}
		return best;
	}

	public Rigidbody2D GetPoint(int index)
	{
		if (!built || index < 0 || index >= points.Length) return null;
		return points[index];
	}

	void ClearChildren()
	{
		for (int i = transform.childCount - 1; i >= 0; i--)
		{
			Transform child = transform.GetChild(i);
			if (Application.isPlaying) Destroy(child.gameObject); else DestroyImmediate(child.gameObject);
		}
		if (mesh != null) { if (Application.isPlaying) Destroy(mesh); else DestroyImmediate(mesh); mesh = null; }
		if (fillMat != null) { if (Application.isPlaying) Destroy(fillMat); else DestroyImmediate(fillMat); fillMat = null; }
		built = false; points = null; restUvs = null; clayRest = null; clayOffset = null; clayTarget = null; clayRingScale = null; clayVertCount = 0;
		for (int i = 0; i < activePresses.Length; i++) activePresses[i].active = false;
	}

	static Material CreateSpriteMaterial(Color color, Texture tex)
	{
		Shader shader = Shader.Find("Sprites/Default");
		if (shader == null) shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default");
		if (shader == null) shader = Shader.Find("Unlit/Color");
		Material mat = new Material(shader); mat.color = color;
		if (tex != null) mat.mainTexture = tex;
		return mat;
	}

	float SignedArea(List<Vector2> shape)
	{
		float area = 0f;
		for (int i = 0; i < shape.Count; i++)
		{
			Vector2 a = shape[i]; Vector2 b = shape[(i + 1) % shape.Count];
			area += a.x * b.y - b.x * a.y;
		}
		return area * 0.5f;
	}

	void EnsureCounterClockwise(List<Vector2> shape) { if (SignedArea(shape) < 0f) shape.Reverse(); }

	float DistancePointSegment(Vector2 p, Vector2 a, Vector2 b)
	{
		Vector2 ab = b - a; float len2 = ab.sqrMagnitude;
		if (len2 < 0.000001f) return Vector2.Distance(p, a);
		float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
		return Vector2.Distance(p, a + ab * t);
	}

	float EstimateRadiusFromRest()
	{
		if (restRadii == null || restRadii.Length == 0) return radius;
		float sum = 0f;
		for (int i = 0; i < restRadii.Length; i++) sum += restRadii[i];
		return sum / restRadii.Length;
	}
}