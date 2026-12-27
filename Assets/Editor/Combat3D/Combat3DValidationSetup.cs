#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

public static class Combat3DValidationSetup
{
    public const string ScenePath = "Assets/Scenes/Combat3DValidation.unity";
    static readonly string[] Names = { "Warrior", "Mage", "Archer", "PairHand", "SignHolder", "Clown" };

    public static string Build()
    {
        if (Application.isPlaying) throw new Exception("Stop Play first");
        if (SceneManager.GetActiveScene().isDirty) throw new Exception("현재 씬의 변경부터 저장하세요.");
        // 기존 Test는 저장 상태를 확인한 뒤 닫으며 파일을 덮어쓰지 않는다.
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        scene.name = "Combat3DValidation";
        var preview = new GameObject("AssetPreview").AddComponent<Combat3DAssetPreview>();
        preview.actors = new GameObject[16];
        preview.attacks = new AnimationClip[16];
        preview.hits = new AnimationClip[16];
        for (int i = 0; i < 6; i++)
        {
            string path = "Assets/Art/Combat3D/Generated/" + (i < 3 ? "Players/" : "Monsters/") + Names[i] + ".prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) throw new Exception("Prefab missing: " + path);
            var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            actor.name = Names[i];
            if (i >= 3) actor.transform.rotation = Quaternion.Euler(0, 180, 0); // 몬스터 원본 +Z 정면을 진열 카메라(-Z)에 향하게.
            preview.actors[i] = actor;
            var animator = actor.GetComponentInChildren<Animator>(true);
            if (animator != null && animator.runtimeAnimatorController != null)
            {
                var clips = animator.runtimeAnimatorController.animationClips;
                preview.attacks[i] = clips.FirstOrDefault(c => c.name.Contains("Attack") && !c.name.Contains("Hit")) ?? clips.FirstOrDefault(c => c.name == "Take 001");
                preview.hits[i] = clips.FirstOrDefault(c => c.name.Contains("Hit") && !c.name.Contains("Attack"));
                animator.enabled = false;
            }
            actor.SetActive(i == 0);
        }
        // 배경10개도 같은 검증 씬에서 개별로 관찰한다. 원본 모델은 그대로 두고 인스턴스만 진열 크기로 맞춘다.
        var stagePrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Art/Combat3D/Generated/Stage/Stage.prefab");
        var stageMeshes = stagePrefab.GetComponentsInChildren<MeshRenderer>(true);
        for (int i = 0; i < stageMeshes.Length && i < 10; i++)
        {
            var actor = new GameObject(stageMeshes[i].name);
            var model = UnityEngine.Object.Instantiate(stageMeshes[i].gameObject, actor.transform, false);
            model.SetActive(true);
            var bounds = model.GetComponent<Renderer>().bounds;
            float scale = Mathf.Min(2.4f / Mathf.Max(.01f, bounds.size.y), 4.5f / Mathf.Max(.01f, bounds.size.x));
            actor.transform.localScale = Vector3.one * scale;
            model.transform.position -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z) * scale;
            preview.actors[6 + i] = actor;
            actor.SetActive(false);
        }
        var camera = new GameObject("ValidationCamera").AddComponent<Camera>();
        camera.tag = "MainCamera";
        camera.transform.position = new Vector3(3, 2, -6);
        camera.transform.LookAt(new Vector3(0, 1, 0));
        camera.orthographic = true;
        camera.orthographicSize = 1.7f;
        camera.backgroundColor = new Color(.14f, .15f, .18f);
        camera.clearFlags = CameraClearFlags.SolidColor;
        preview.previewCamera = camera;
        var key = new GameObject("Key").AddComponent<Light>();
        key.type = LightType.Directional;
        key.intensity = 1.8f;
        key.transform.rotation = Quaternion.Euler(40, -35, 0);
        var fill = new GameObject("Fill").AddComponent<Light>();
        fill.type = LightType.Directional; fill.intensity = .7f;
        fill.transform.rotation = Quaternion.Euler(20, 150, 0);
        RenderSettings.ambientLight = new Color(.45f, .45f, .5f);
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.name = "DiagnosticFloor";
        preview.diagnosticFloor = floor;
        floor.transform.position = new Vector3(0, -.04f, 0);
        floor.transform.localScale = new Vector3(15, .06f, 8);
        var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        material.color = new Color(.25f, .22f, .19f);
        const string materialPath = "Assets/Art/Combat3D/Generated/ValidationFloor.mat";
        var oldMaterial = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        if (oldMaterial == null) { AssetDatabase.CreateAsset(material, materialPath); oldMaterial = material; }
        else UnityEngine.Object.DestroyImmediate(material);
        floor.GetComponent<Renderer>().sharedMaterial = oldMaterial;
        var canvas = new GameObject("ValidationUI", typeof(Canvas), typeof(UnityEngine.UI.CanvasScaler), typeof(UnityEngine.UI.GraphicRaycaster));
        canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvas.GetComponent<UnityEngine.UI.CanvasScaler>();
        scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        preview.label = MapSceneBuilder.Text("Status", canvas.transform, "3D 자산 검증", 0, 460, 1300, 90, 28);
        for (int i = 0; i < 6; i++)
        {
            int index = i;
            var button = MapSceneBuilder.Button(Names[i], canvas.transform, Names[i], -650 + i * 260, -430, 240, 60);
            // Inspector에서 볼 수 있는 고정 인자 UnityEvent 연결.
            UnityEventTools.AddIntPersistentListener(button.onClick, preview.Select, index);
        }
        var nextStage = MapSceneBuilder.Button("NextStage", canvas.transform, "무대·소품 다음", -650, -505, 280, 55);
        UnityEventTools.AddPersistentListener(nextStage.onClick, preview.NextStage);
        var attack = MapSceneBuilder.Button("Attack", canvas.transform, "공격 재생", -300, -505, 250, 55);
        UnityEventTools.AddPersistentListener(attack.onClick, preview.Attack);
        var hit = MapSceneBuilder.Button("Hit", canvas.transform, "피격 재생", 0, -505, 250, 55);
        UnityEventTools.AddPersistentListener(hit.onClick, preview.Hit);
        var stop = MapSceneBuilder.Button("Stop", canvas.transform, "원래 자세", 300, -505, 250, 55);
        UnityEventTools.AddPersistentListener(stop.onClick, preview.Stop);
        new GameObject("EventSystem", typeof(UnityEngine.EventSystems.EventSystem), typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        return ScenePath;
    }
}
#endif
