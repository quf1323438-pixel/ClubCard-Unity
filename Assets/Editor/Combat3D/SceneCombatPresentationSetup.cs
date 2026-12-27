using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scene 기반 전투 연출 설치(PM 실행 전용). 활성 씬의 CombatSceneRig 아래에 저장용 Spot Light 풀 3개를 만들고
// CombatSpotlightController.scenePool / Director·Spotlight 참조를 연결한다.
// - 씬 저장은 하지 않는다(dirty 표시만). PM이 확인 후 저장한다.
// - 반복 실행: 이미 있는 Light/풀 루트/참조는 다시 만들거나 바꾸지 않는다. 빈 칸만 채운다.
// - SceneSpot_i는 풀 개체 + Edit 위치 참고(Gizmo)용이다. Play 중 위치·회전·밝기·색·spotAngle·range·shadows·cullingMask는
//   CombatSpotlightController가 배우 anchor 기준으로 매 프레임 정한다(권위). 씬 Light Inspector의 그 값들은 Play에 적용되지 않는다.
//   생성 시 기본값은 Edit 상태(꺼짐·무대 레이어)를 위한 것뿐이다. 조절은 CombatSpotlightController Inspector에서 한다.
// - 커튼·Rig·WorldView·표찰은 읽기만 한다.
public static class SceneCombatPresentationSetup
{
    public const string PoolRootName = "SpotlightPool";
    public const int PoolSize = 3;

    [MenuItem("Tools/Combat3D/Scene/Install Presentation Lights")]
    public static string Install()
    {
        CombatSceneRig rig = Object.FindAnyObjectByType<CombatSceneRig>(FindObjectsInactive.Include);
        if (rig == null) return "FAIL: CombatSceneRig 없음(먼저 Scene Stage 설치)";
        CombatPresentationDirector director = Object.FindAnyObjectByType<CombatPresentationDirector>(FindObjectsInactive.Include);
        if (director == null) return "FAIL: CombatPresentationDirector 없음(먼저 Install Presentation)";

        List<string> log = new List<string>();
        Undo.SetCurrentGroupName("Install Scene Presentation Lights");
        int group = Undo.GetCurrentGroup();

        // 1) Spotlight 컴포넌트·참조(빈 칸만).
        CombatSpotlightController spot = director.spotlights != null ? director.spotlights : director.GetComponent<CombatSpotlightController>();
        if (spot == null) { spot = Undo.AddComponent<CombatSpotlightController>(director.gameObject); log.Add("Spotlight 추가"); }
        Undo.RecordObject(spot, "Link Spotlight");
        Undo.RecordObject(director, "Link Director");
        if (director.spotlights == null) director.spotlights = spot;
        if (spot.world == null) spot.world = director.world;
        if (spot.battle == null) spot.battle = director.battle;
        if (spot.director == null) spot.director = director;
        if (spot.beamShader == null) spot.beamShader = AssetDatabase.LoadAssetAtPath<Shader>(SpotlightSetup.BeamShaderPath);

        // 2) 풀 루트: Rig 바로 아래 이름으로 찾고 없을 때만 생성.
        Transform root = rig.transform.Find(PoolRootName);
        if (root == null)
        {
            GameObject go = new GameObject(PoolRootName);
            Undo.RegisterCreatedObjectUndo(go, "Create SpotlightPool");
            go.transform.SetParent(rig.transform, false);
            go.layer = rig.stageLayer;
            root = go.transform;
            log.Add("풀 루트 생성");
        }

        // 3) Light 3개: 기존 scenePool 슬롯 > 루트 자식 SceneSpot_i > 새로 생성. 기존 것은 값 변경 없음.
        Light[] lights = new Light[PoolSize];
        if (spot.scenePool != null)
            for (int i = 0; i < Mathf.Min(PoolSize, spot.scenePool.Length); i++) lights[i] = spot.scenePool[i];
        for (int i = 0; i < PoolSize; i++)
        {
            if (lights[i] != null) continue;
            Transform t = root.Find("SceneSpot_" + i);
            Light l = t != null ? t.GetComponent<Light>() : null;
            if (l == null) { l = CreateLight(root, i, rig); log.Add("SceneSpot_" + i + " 생성"); }
            lights[i] = l;
        }
        if (spot.scenePool == null || spot.scenePool.Length != PoolSize || !Same(spot.scenePool, lights))
        {
            spot.scenePool = lights;
            log.Add("scenePool 연결");
        }

        EditorUtility.SetDirty(spot);
        EditorUtility.SetDirty(director);
        EditorSceneManager.MarkSceneDirty(director.gameObject.scene);
        Undo.CollapseUndoOperations(group);
        string report = Check();
        return (log.Count > 0 ? string.Join(", ", log) : "변경 없음(기존 값 보존)") + "\n" + report;
    }

    static Light CreateLight(Transform root, int index, CombatSceneRig rig)
    {
        GameObject go = new GameObject("SceneSpot_" + index);
        Undo.RegisterCreatedObjectUndo(go, "Create SceneSpot");
        go.transform.SetParent(root, false);
        go.layer = rig.stageLayer;
        // 편집 시 위치 참고용: 대응 슬롯 위(플레이어=0, 적 슬롯 1~2). 런타임은 실제 anchor로 다시 놓는다.
        Transform spawn = index == 0 ? rig.GetSpawn(true, 0) : rig.GetSpawn(false, index - 1);
        Vector3 basePos = spawn != null ? spawn.position : root.position;
        go.transform.position = basePos + Vector3.up * 4.5f;
        go.transform.rotation = Quaternion.LookRotation(Vector3.down + Vector3.forward * 0.3f);
        Light l = go.AddComponent<Light>();
        l.type = LightType.Spot;
        l.lightmapBakeType = LightmapBakeType.Realtime;
        l.shadows = LightShadows.None;
        l.color = new Color(1f, 0.93f, 0.80f, 1f);
        l.range = 12f;
        l.spotAngle = 40f;
        l.innerSpotAngle = 22f;
        l.intensity = 0f;
        l.cullingMask = 1 << rig.stageLayer; // 무대 레이어만(UI·다른 레이어 비조명)
        l.enabled = false;                   // 런타임 풀이 켤 때만 켠다
        return l;
    }

    static bool Same(Light[] a, Light[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // 읽기 전용 점검(씬 변경 없음).
    [MenuItem("Tools/Combat3D/Scene/Check Presentation Lights")]
    public static string Check()
    {
        CombatSceneRig rig = Object.FindAnyObjectByType<CombatSceneRig>(FindObjectsInactive.Include);
        CombatSpotlightController spot = Object.FindAnyObjectByType<CombatSpotlightController>(FindObjectsInactive.Include);
        CombatPresentationDirector director = Object.FindAnyObjectByType<CombatPresentationDirector>(FindObjectsInactive.Include);
        List<string> issues = new List<string>();
        if (rig == null) issues.Add("Rig 없음");
        if (director == null) issues.Add("Director 없음");
        if (spot == null) issues.Add("Spotlight 없음");
        if (director != null && director.spotlights != spot) issues.Add("director.spotlights 불일치");
        if (director != null && director.world == null) issues.Add("director.world 없음");
        if (director != null && director.world != null && director.world.sceneRig != rig) issues.Add("world.sceneRig 미연결/불일치(actors 담당·PM)");
        int n = 0;
        if (spot != null)
        {
            if (spot.beamShader == null) issues.Add("beamShader 없음");
            if (spot.world == null) issues.Add("spot.world 없음");
            int layer = rig != null ? rig.stageLayer : -1;
            for (int i = 0; spot.scenePool != null && i < spot.scenePool.Length; i++)
            {
                Light l = spot.scenePool[i];
                if (l == null) { issues.Add("scenePool[" + i + "] 비어 있음"); continue; }
                n++;
                if (l.type != LightType.Spot) issues.Add(l.name + " Spot 아님");
                if (layer >= 0 && l.cullingMask != 1 << layer) issues.Add(l.name + " cullingMask≠stageLayer(Edit 표시만 다름, Play는 컨트롤러가 덮음)");
                if (l.enabled && l.intensity > 0f) issues.Add(l.name + " 편집 상태에서 켜짐");
                if (l.lightmapBakeType != LightmapBakeType.Realtime) issues.Add(l.name + " Realtime 아님");
            }
        }
        return (issues.Count == 0 ? "OK" : "WARN: " + string.Join(" / ", issues)) + " | scenePool " + n + "/" + PoolSize;
    }
}
