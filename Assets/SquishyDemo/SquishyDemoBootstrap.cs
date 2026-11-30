using UnityEngine;

/// <summary>
/// Drop this on an empty GameObject in an empty scene and Press Play.
/// Assign Source Sprite in Inspector to texture the toy.
/// </summary>
public class SquishyDemoBootstrap : MonoBehaviour
{
	[Header("Toy")]
	[SerializeField] Sprite sourceSprite;
	[SerializeField] int pointCount = 16;
	[SerializeField] float toyRadius = 1.15f;
	[SerializeField] Vector2 toySpawn = new Vector2(0f, 0.5f);
	[SerializeField] float shapeSpringK = 18f;
	[SerializeField] float pressure = 0.6f;
	[SerializeField] float edgeFrequency = 7f;

	[Header("Shape Source")]
	[SerializeField] bool useSpritePhysicsShape = false;
	[SerializeField] bool useRuntimeAlphaShape = true;
	[SerializeField, Range(0.01f, 0.99f)] float alphaThreshold = 0.12f;
	[SerializeField] int alphaScanStep = 2;

	[Header("Sticky")]
	[SerializeField] bool enableSticky = true;
	[SerializeField] float stickyBreakForce = 40f;

	[Header("World")]
	[SerializeField] float boundsWidth = 6.5f;
	[SerializeField] float boundsHeight = 10f;
	[SerializeField] float wallThickness = 0.4f;
	[SerializeField] bool createCamera = true;
	[SerializeField] bool showHint = true;

	SquishySoftBody toy;
	bool spawned;

	void Start()
	{
		if (spawned)
			return;

		SetupCamera();
		SetupBounds();
		SetupToy();
		spawned = true;
	}

	void SetupCamera()
	{
		Camera cam = Camera.main;
		if (cam == null && createCamera)
		{
			GameObject camGo = new GameObject("Main Camera");
			cam = camGo.AddComponent<Camera>();
			camGo.tag = "MainCamera";
			camGo.AddComponent<AudioListener>();
		}

		if (cam != null)
		{
			cam.orthographic = true;
			cam.orthographicSize = boundsHeight * 0.55f;
			cam.transform.position = new Vector3(0f, 0f, -10f);
			cam.backgroundColor = new Color(0.12f, 0.14f, 0.18f, 1f);
			cam.clearFlags = CameraClearFlags.SolidColor;
		}
	}

	void SetupBounds()
	{
		Transform world = new GameObject("DemoWorld").transform;
		world.SetParent(transform, false);

		CreateWall(world, "Floor", new Vector2(0f, -boundsHeight * 0.5f), new Vector2(boundsWidth + wallThickness * 2f, wallThickness));
		CreateWall(world, "Ceiling", new Vector2(0f, boundsHeight * 0.5f), new Vector2(boundsWidth + wallThickness * 2f, wallThickness));
		CreateWall(world, "WallL", new Vector2(-boundsWidth * 0.5f, 0f), new Vector2(wallThickness, boundsHeight));
		CreateWall(world, "WallR", new Vector2(boundsWidth * 0.5f, 0f), new Vector2(wallThickness, boundsHeight));
	}

	void CreateWall(Transform parent, string name, Vector2 pos, Vector2 size)
	{
		GameObject go = new GameObject(name);
		go.transform.SetParent(parent, false);
		go.transform.position = pos;
		go.layer = 0;
		go.transform.localScale = new Vector3(size.x, size.y, 1f);

		BoxCollider2D box = go.AddComponent<BoxCollider2D>();
		box.size = Vector2.one;

		SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
		sr.sprite = TextureSprite(Color.white);
		sr.color = new Color(0.35f, 0.55f, 0.75f, 0.9f);
	}

	void SetupToy()
	{
		GameObject toyGo = new GameObject("SquishyToy");
		toyGo.transform.SetParent(transform, false);
		toyGo.transform.position = toySpawn;

		toy = toyGo.AddComponent<SquishySoftBody>();
		toy.ConfigureForDemo(pointCount, toyRadius, shapeSpringK, pressure, edgeFrequency);
		toy.ConfigureShapeSource(useSpritePhysicsShape, useRuntimeAlphaShape, alphaThreshold, alphaScanStep);
		if (sourceSprite != null)
			toy.SetSprite(sourceSprite);
		toy.Build();
		if (sourceSprite != null)
			toy.SetSprite(sourceSprite);

		if (enableSticky)
		{
			Rigidbody2D[] pts = toy.Points;
			for (int i = 0; i < pts.Length; i++)
			{
				SquishyPointSticky sticky = pts[i].gameObject.AddComponent<SquishyPointSticky>();
				sticky.ConfigureForDemo(stickyBreakForce);
			}
		}

		SquishyFingerDrag drag = toyGo.AddComponent<SquishyFingerDrag>();
		drag.SetBody(toy);
	}

	static Sprite TextureSprite(Color color)
	{
		Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
		tex.SetPixel(0, 0, color);
		tex.Apply();
		return Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f);
	}

	void OnGUI()
	{
		if (!showHint)
			return;

		const float pad = 12f;
		GUI.color = Color.white;
		GUI.Label(new Rect(pad, pad, 640f, 110f),
			"SQUISHY DEMO\n" +
			"- Assign Source Sprite on SquishyDemoBootstrap\n" +
			"- Press / hold = squish (compress + bulge)\n" +
			"- Release = spring back | walls sticky");
	}
}
