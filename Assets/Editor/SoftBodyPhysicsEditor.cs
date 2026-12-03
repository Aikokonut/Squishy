
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(SoftBodyPhysics))]
public sealed class SoftBodyPhysicsEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        EditorGUILayout.Space(8);

        SoftBodyPhysics body = (SoftBodyPhysics)target;

        if (GUILayout.Button("Generate / Rebuild Soft Body Nodes"))
        {
            Undo.RegisterFullObjectHierarchyUndo(body.gameObject, "Generate Soft Body");
            body.GenerateNodes();
            EditorUtility.SetDirty(body);
        }
    }
}
