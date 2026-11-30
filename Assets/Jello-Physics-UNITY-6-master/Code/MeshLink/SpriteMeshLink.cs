

using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

public class SpriteMeshLink : MeshLink
{
    /// <summary>
    /// The Sprite objects linked by this MeshLink.
    /// Contains each Sprite from the SpriteMeshLink.texture.
    /// </summary>
    public Sprite[] sprites;

    /// <summary>
    /// The source Texture2D for the SpriteMeshLink.sprites array.
    /// </summary>
    public Texture2D texture;

    /// <summary>
    /// The selected SpriteMeshLink.sprites index.
    /// </summary>
    public int selectedSprite;

    /// <summary>
    /// Set SpriteMeshLink.texture and SpriteMeshLink.sprites.
    /// </summary>
    /// <param name="sourceTexture">The source Texture2D.</param>
    /// <param name="textureSprites">The Texture2D Sprite objects.</param>
    public void SetTextureAndSprites(Texture2D sourceTexture, Sprite[] textureSprites)
    {
        texture = sourceTexture;
        sprites = textureSprites;
        if (selectedSprite < 0 || (sprites != null && selectedSprite >= sprites.Length))
            selectedSprite = 0;

        SelectSprite(selectedSprite);
    }

    /// <summary>
    /// Select a Sprite and apply the corresponding MeshLink.LinkedMeshFilter.sharedMesh.uv offset.
    /// </summary>
    /// <param name="index">The Index of the Sprite.</param>
    public void SelectSprite(int index)
    {
        if (sprites == null || sprites.Length == 0 || texture == null)
            return;

        if (index < 0 || index > sprites.Length)
            index = 0;

        selectedSprite = index;

        Sprite sprite = sprites[index];

        Vector2 length = new Vector2(texture.width, texture.height);

        ApplyNewOffset(-new Vector2((sprite.rect.x + sprite.rect.width * 0.5f - sprite.texture.width * 0.5f) / length.x,
            (sprite.rect.y + sprite.rect.height * 0.5f - sprite.texture.height * 0.5f) / length.y));
    }

    /// <summary>
    /// Initialize the SpriteMeshLink.
    /// </summary>
    /// <param name="forceUpdate">Whether to force an update to the MeshLink and MeshLink.LinkedMeshFilter.sharedMesh.</param>
    public override void Initialize(bool forceUpdate = false)
    {
        base.Initialize(forceUpdate);

        meshLinkType = MeshLinkType.SpriteMeshLink;

        if (sprites == null || sprites.Length == 0 || texture == null)
        {
            Debug.LogWarning("No sprites and/or texture found. exiting operation.");
            return;
        }

        if (LinkedMeshRenderer.sharedMaterial == null)
            LinkedMeshRenderer.sharedMaterial = new Material(Shader.Find("Sprites/Default"));

        if (LinkedMeshRenderer.sharedMaterial.mainTexture == null)
            LinkedMeshRenderer.sharedMaterial.mainTexture = texture;


        if (selectedSprite < 0 || selectedSprite >= sprites.Length)
            selectedSprite = 0;

        Sprite sprite = sprites[selectedSprite];

        if (sprite == null)
            return;

        if (forceUpdate || LinkedMeshFilter.sharedMesh.vertexCount != body.Shape.VertexCount)
        {
            // if (LinkedMeshFilter.sharedMesh.vertexCount != body.Shape.VertexCount)
                LinkedMeshFilter.sharedMesh.Clear();

            vertices = new Vector3[body.Shape.VertexCount];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = (Vector3)body.Shape.getVertex(i);

            Vector2 length = new Vector2(sprite.texture.width, sprite.texture.height);
            float pixelsToUnits = sprite.textureRect.width / sprite.bounds.size.x;
            length /= pixelsToUnits;

            Vector2[] uvPts = new Vector2[body.Shape.VertexCount];

            for (int i = 0; i < uvPts.Length; i++)
            {
                uvPts[i] = body.Shape.getVertex(i) - pivotOffset;
                uvPts[i] = JelloVectorTools.rotateVector(uvPts[i], angle);
                uvPts[i] = new Vector2(uvPts[i].x / scale.x, uvPts[i].y / scale.y);
                uvPts[i] = new Vector2(0.5f + uvPts[i].x / length.x, 0.5f + uvPts[i].y / length.y);
                uvPts[i] -= offset;
            }

            LinkedMeshFilter.sharedMesh.vertices = vertices;
            LinkedMeshFilter.sharedMesh.uv = uvPts;
            LinkedMeshFilter.sharedMesh.triangles = body.Shape.Triangles;
            LinkedMeshFilter.sharedMesh.colors = null;
            if (CalculateNormals)
                LinkedMeshFilter.sharedMesh.RecalculateNormals();
            if (CalculateTangents)
                calculateMeshTangents();

            LinkedMeshFilter.sharedMesh.RecalculateBounds();
            // LinkedMeshFilter.sharedMesh.Optimize(); BUGS HERE (SPENT 5 HOURS TO FIND IT )
            LinkedMeshFilter.sharedMesh.MarkDynamic();
        }
    }


    /// <summary>
    /// Update the MeshLink.LinkedMeshFilter.sharedMesh.vertices.
    /// This is called each Update() and drives the continuous MeshLink.LinkedMeshFilter.sharedMesh deformation.
    /// </summary>
    /// <param name="points">The basis of the new MeshLink.LinkedMeshFilter.sharedMesh.vertices.</param>

    public override void UpdateMesh(Vector2[] points)
    {
        
        
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = (Vector3)points[i];

        LinkedMeshFilter.sharedMesh.vertices = vertices;
        LinkedMeshFilter.sharedMesh.RecalculateBounds();
    }


    /// <summary>
    /// Update the pivot point.
    /// </summary>
    /// <param name="change">The amount by which to change the pivot point.</param>
    /// <param name="monoBehavior">The MonoBehavior that may have been affected by change in pivot point. This is used mainly for setting it dirty in the Editor.</param>
    /// <returns>Whether the pivot point was updated.</returns>
    public override bool UpdatePivotPoint(Vector2 change, out MonoBehaviour monoBehavior)
    {
        if (LinkedMeshFilter.sharedMesh == null)
            Initialize(true);

        pivotOffset -= change; //TODO update this in all mesh links!!!!

        vertices = LinkedMeshFilter.sharedMesh.vertices;
        for (int i = 0; i < LinkedMeshFilter.sharedMesh.vertices.Length; i++)
            vertices[i] -= (Vector3)change;

        LinkedMeshFilter.sharedMesh.vertices = vertices;

        return base.UpdatePivotPoint(change, out monoBehavior);
    }
}