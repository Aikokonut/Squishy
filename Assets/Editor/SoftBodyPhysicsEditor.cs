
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

        if (GUILayout.Button("Generate Soft Body Particles"))
        {
            Undo.RegisterFullObjectHierarchyUndo(body.gameObject, "Generate Soft Body");
            body.GenerateParticles();
            EditorUtility.SetDirty(body);
        }

        if (GUILayout.Button("Regenerate Soft Body Particles"))
        {
            Undo.RegisterFullObjectHierarchyUndo(body.gameObject, "Regenerate Soft Body");
            body.RegenerateParticles();
            EditorUtility.SetDirty(body);
        }
    }
}
