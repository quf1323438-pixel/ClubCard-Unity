using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scene 기반 전투 무대 설치(scene-stage 소유). 실행은 PM 단독(Edit Mode). 씬은 저장하지 않고 dirty만 표시한다.
// Install()은 반복 실행해도 안전하다:
//   - 없는 오브젝트/컴포넌트만 만든다. 이미 있는 Transform·Camera·무대·재질 값은 덮어쓰지 않고 참조만 보완한다.
//   - 무대는 SceneCombat/Stage/CombatStage_Baked가 없을 때만 1회 굽는다(현재 CombatComposition 수동값 기준). 조용한 재생성 없음.
//   - 다시 굽고 싶으면 CombatStage_Baked를 직접 지운 뒤 Install.
// RestoreLegacy(): Rig 연결만 끊어 기존 RT 구조로 되돌린다(SceneCombat 오브젝트는 남긴다).
public static class SceneCombatStageSetup
{
    const string RootName = "SceneCombat";
    const string StagePrefabPath = "Assets/Art/Combat3D/Generated/Stage/Stage.prefab";
    const string ApronMatPath = "Assets/Art/Combat3D/Generated/Stage/SceneCombatApron.mat";

    // 초기 배치(기존 home 좌표 근사). 이후 Scene에서 수동 조정 — Install은 다시 쓰지 않는다.
    static readonly Vector3 PlayerPos = new Vector3(-3.09f, 0f, 0f);
    const float PlayerYaw = 20f, PlayerScale = 0.85f;
    static readonly Vector3[] EnemyPos = { new Vector3(-0.06f, 0f, 0f), new Vector3(1.49f, 0f, 0f), new Vector3(3.04f, 0f, 0f) };
    const float EnemyYaw = 230f;
    static readonly float[] EnemyScale = { 0.72f, 0.72f, 0.76f };

    [MenuItem("Tools/Combat3D/Scene Combat/Install Stage Rig (active scene)")]
    public static void InstallMenu() { Debug.Log(Install()); }

    [MenuItem("Tools/Combat3D/Scene Combat/Restore Legacy (unlink rig)")]
    public static void RestoreLegacyMenu() { Debug.Log(RestoreLegacy()); }

    public static string Install()
    {
        if (Application.isPlaying) throw new System.Exception("Play 중에는 설치하지 않습니다.");
        var log = new StringBuilder("SceneCombat 무대 설치(씬 저장 안 함)\n");
        var scene = EditorSceneManager.GetActiveScene();

        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>(FindObjectsInactive.Include);
        CombatStageEnvironment env = world != null && world.environment != null ? world.environment : Object.FindAnyObjectByType<CombatStageEnvironment>(FindObjectsInactive.Include);
        CombatComposition comp = world != null ? world.composition : null;

        // 루트(원점 선호)
        GameObject rootGo = null;
        foreach (GameObject g in scene.GetRootGameObjects()) if (g.name == RootName) { rootGo = g; break; }
        if (rootGo == null)
        {
            rootGo = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(rootGo, "Create SceneCombat");
            log.AppendLine("SceneCombat 생성(원점)");
        }
        else log.AppendLine("기존 SceneCombat 재사용");

        CombatSceneRig rig = rootGo.GetComponent<CombatSceneRig>();
        if (rig == null) { rig = Undo.AddComponent<CombatSceneRig>(rootGo); rig.disableBackgroundInBattle = true; }
        Undo.RecordObject(rig, "Link SceneCombat Rig");
        if (env != null) rig.stageLayer = env.stageLayer;

        bool created;
        rig.stageRoot = Child(rootGo.transform, "Stage", out created);
        rig.actorsRoot = Child(rootGo.transform, "Actors", out created);

        rig.playerSpawn = Child(rig.actorsRoot, "PlayerSpawn", out created);
        if (created) SetPose(rig.playerSpawn, PlayerPos, PlayerYaw, PlayerScale);
        if (rig.enemySlots == null || rig.enemySlots.Length != 3) rig.enemySlots = new Transform[3];
        for (int i = 0; i < 3; i++)
        {
            rig.enemySlots[i] = Child(rig.actorsRoot, "EnemySlot" + (i + 1), out created);
            if (created) SetPose(rig.enemySlots[i], EnemyPos[i], EnemyYaw, EnemyScale[i]);
        }
        log.AppendLine("배치 지점: PlayerSpawn, EnemySlot1~3 (기존 Transform 보존)");

        // 전투 카메라: 새로 만들 때만 기존 카메라 설정 + 구도 수동값으로 초기화
        Transform camT = Child(rootGo.transform, "BattleCamera", out created);
        Camera cam = camT.GetComponent<Camera>();
        if (cam == null)
        {
            cam = Undo.AddComponent<Camera>(camT.gameObject);
            Camera legacy = world != null ? world.worldCamera : null;
            if (legacy != null) { EditorUtility.CopySerialized(legacy, cam); CopyUrpCameraData(legacy.gameObject, camT.gameObject); }
            cam.targetTexture = null;
            cam.clearFlags = CameraClearFlags.SolidColor;
            Color bg = env != null ? env.backdropColor : cam.backgroundColor;
            bg.a = 1f; // 불투명: 직접 출력에서 뒤 화면 비침 없음
            cam.backgroundColor = bg;
            cam.cullingMask = 1 << rig.stageLayer;
            cam.enabled = false; // SetBattleActive가 켠다
            Vector3 pos = comp != null ? comp.cameraPosition : (env != null ? env.cameraPosition : new Vector3(0, 1.05f, -12.9f));
            Vector3 euler = comp != null ? comp.CameraEuler : (env != null ? env.cameraEuler : new Vector3(1f, 0, 0));
            float fov = comp != null ? comp.cameraFov : (env != null ? env.cameraFov : 26f);
            camT.localPosition = pos; camT.localRotation = Quaternion.Euler(euler); camT.localScale = Vector3.one;
            cam.fieldOfView = fov;
            log.AppendLine("BattleCamera 생성: pos=" + pos + " euler=" + euler + " fov=" + fov + (legacy != null ? " (기존 카메라 설정 복사)" : ""));
        }
        else log.AppendLine("기존 BattleCamera 보존(Transform/Camera 값 변경 없음)");
        rig.battleCamera = cam;
        if (cam.targetTexture != null) { Undo.RecordObject(cam, "Clear RT"); cam.targetTexture = null; log.AppendLine("BattleCamera targetTexture 해제"); }

        if (rig.backgroundCamera == null)
        {
            Camera main = Camera.main;
            if (main == null) foreach (Camera c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None)) if (c.CompareTag("MainCamera")) { main = c; break; }
            if (main != null && main != cam && (world == null || main != world.worldCamera)) { rig.backgroundCamera = main; log.AppendLine("배경 카메라 연결: " + main.name); }
            else log.AppendLine("[WARN] 배경 카메라 미연결(MainCamera 없음) → Inspector에서 지정");
        }
        if (rig.backgroundCamera != null && (rig.backgroundCamera.cullingMask & (1 << rig.stageLayer)) != 0)
        {
            Undo.RecordObject(rig.backgroundCamera, "Mask Stage Layer");
            rig.backgroundCamera.cullingMask &= ~(1 << rig.stageLayer);
            EditorUtility.SetDirty(rig.backgroundCamera);
            log.AppendLine("배경 카메라 mask에서 layer " + rig.stageLayer + " 제외(저장)");
        }
        EditorUtility.SetDirty(rig);

        // 무대 1회 굽기
        if (env != null)
        {
            Undo.RecordObject(env, "Link SceneCombat Stage");
            if (env.stagePrefab == null) env.stagePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(StagePrefabPath);
            Transform baked = rig.stageRoot.Find(CombatStageEnvironment.BakedStageName);
            if (baked == null)
            {
                if (comp != null) CopyCompositionToEnv(comp, env);
                if (env.sceneApronMaterial == null) env.sceneApronMaterial = EnsureApronMaterial(env, log);
                if (env.useApron && env.sceneApronMaterial == null) throw new System.Exception(log + "앞면 재질 asset 없이 굽지 않습니다(MPB는 저장되지 않음).");
                GameObject go = env.BakeStatic(rig.stageRoot, ActorZone(rig));
                if (go != null)
                {
                    ClearHideFlags(go);
                    Undo.RegisterCreatedObjectUndo(go, "Bake Stage");
                    log.AppendLine("무대 1회 굽기 완료: " + go.name + " (DontSave 없음)\n" + env.LastBuildReport);
                }
                else log.AppendLine("[WARN] 무대 굽기 실패(stagePrefab 확인)");
            }
            else log.AppendLine("기존 저장 무대 보존(재생성 없음)");
            MoveKeyLight(env, world, rootGo.transform, log);
            env.sceneRig = rig;
            EditorUtility.SetDirty(env);
        }
        else log.AppendLine("[WARN] CombatStageEnvironment 없음 → 무대 미굽기");

        // WorldView.sceneRig 연결(actors 소유 필드: 존재할 때만, 직렬화 경로로)
        if (world != null)
        {
            var so = new SerializedObject(world);
            var p = so.FindProperty("sceneRig");
            if (p != null) { p.objectReferenceValue = rig; so.ApplyModifiedProperties(); log.AppendLine("WorldView.sceneRig 연결"); }
            else log.AppendLine("WorldView.sceneRig 필드 아직 없음(actors 통합 후 재실행)");
        }

        EditorSceneManager.MarkSceneDirty(scene);
        return log.ToString();
    }

    public static string RestoreLegacy()
    {
        if (Application.isPlaying) throw new System.Exception("Play 중에는 실행하지 않습니다.");
        var log = new StringBuilder("Legacy 복구: Rig 연결 해제(SceneCombat 오브젝트는 보존, 씬 저장 안 함)\n");
        foreach (CombatStageEnvironment env in Object.FindObjectsByType<CombatStageEnvironment>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        { Undo.RecordObject(env, "Unlink Rig"); env.sceneRig = null; EditorUtility.SetDirty(env); log.AppendLine("Environment.sceneRig 해제"); }
        foreach (CombatWorldView world in Object.FindObjectsByType<CombatWorldView>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            var so = new SerializedObject(world);
            var p = so.FindProperty("sceneRig");
            if (p != null) { p.objectReferenceValue = null; so.ApplyModifiedProperties(); log.AppendLine("WorldView.sceneRig 해제"); }
        }
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        return log.ToString();
    }

    // 기존 key light(env.keyLight 또는 worldRoot/"Combat3D Key Light")를 SceneCombat 아래로 1회 이동. 새 Light는 만들지 않는다.
    // legacy worldRoot 로컬 = SceneCombat 로컬 좌표계이므로 로컬 위치/회전을 그대로 옮긴다(강도·색·그림자 등 Light 값은 무변경).
    static void MoveKeyLight(CombatStageEnvironment env, CombatWorldView world, Transform sceneRoot, StringBuilder log)
    {
        Light key = env.keyLight;
        if (key == null && world != null && world.worldRoot != null)
        {
            Transform k = world.worldRoot.Find("Combat3D Key Light");
            if (k != null) key = k.GetComponent<Light>();
        }
        if (key == null) { log.AppendLine("[WARN] 기존 key light 없음 → 이동 생략(새로 만들지 않음)"); return; }
        if (key.transform.IsChildOf(sceneRoot)) { log.AppendLine("key light 이미 SceneCombat 아래(보존): " + key.name); }
        else
        {
            Vector3 lp = key.transform.localPosition; Quaternion lr = key.transform.localRotation;
            Undo.SetTransformParent(key.transform, sceneRoot, "Move Key Light");
            Undo.RecordObject(key.transform, "Move Key Light");
            key.transform.localPosition = lp;
            key.transform.localRotation = lr;
            log.AppendLine("key light 이동: " + key.name + " → SceneCombat (local pos=" + lp + " rot=" + lr.eulerAngles + ", Light 값 보존)");
        }
        env.keyLight = key;
    }

    static Transform Child(Transform parent, string name, out bool created)
    {
        Transform t = parent.Find(name);
        created = t == null;
        if (created)
        {
            GameObject go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            go.transform.SetParent(parent, false);
            t = go.transform;
        }
        return t;
    }

    static void SetPose(Transform t, Vector3 pos, float yaw, float scale)
    {
        t.localPosition = pos;
        t.localRotation = Quaternion.Euler(0f, yaw, 0f);
        t.localScale = Vector3.one * scale;
    }

    // 굽기용 배우 구간(stageRoot 로컬): 배치 지점들의 바닥 투영 범위.
    static Bounds ActorZone(CombatSceneRig rig)
    {
        Vector3 p = rig.stageRoot.InverseTransformPoint(rig.playerSpawn.position);
        Bounds b = new Bounds(new Vector3(p.x, 0f, p.z), Vector3.zero);
        foreach (Transform s in rig.enemySlots)
            if (s != null) { Vector3 q = rig.stageRoot.InverseTransformPoint(s.position); b.Encapsulate(new Vector3(q.x, 0f, q.z)); }
        return b;
    }

    // CombatComposition.Apply의 env 부분과 동일(World/Director는 건드리지 않음).
    static void CopyCompositionToEnv(CombatComposition comp, CombatStageEnvironment env)
    {
        env.cameraPosition = comp.cameraPosition;
        env.cameraEuler = comp.CameraEuler;
        env.cameraFov = comp.cameraFov;
        env.wallGap = comp.wallGap;
        env.useApron = comp.useApron;
        env.apronDepth = comp.apronDepth;
        env.apronDrop = comp.apronDrop;
        env.apronTint = comp.apronTint;
        env.apronFrameOffset = comp.frameDepthOffset;
        env.frameYOffset = comp.frameYOffset;
    }

    // 런타임 MPB(tint, _BaseMap_ST) 값을 담은 저장용 재질. 원본 바닥 재질은 복제만 하고 변경하지 않는다. 기존 asset은 그대로 재사용.
    static Material EnsureApronMaterial(CombatStageEnvironment env, StringBuilder log)
    {
        Material existing = AssetDatabase.LoadAssetAtPath<Material>(ApronMatPath);
        if (existing != null) { log.AppendLine("기존 앞면 재질 재사용: " + ApronMatPath); return existing; }
        Material src = null;
        if (env.stagePrefab != null)
            foreach (Transform t in env.stagePrefab.GetComponentsInChildren<Transform>(true))
                if (t.name == "SM Prop Stage2") { Renderer r = t.GetComponentInChildren<Renderer>(true); if (r != null) src = r.sharedMaterial; break; }
        if (src == null) { log.AppendLine("[FAIL] Stage2 재질 없음 → 앞면 재질 asset 미생성(굽기 중단)"); return null; }
        Material m = new Material(src) { name = "SceneCombatApron" };
        m.SetColor("_BaseColor", env.apronTint);
        m.SetColor("_Color", env.apronTint);
        Vector4 st = env.apronWoodST;
        m.SetTextureScale("_BaseMap", new Vector2(st.x, st.y));
        m.SetTextureOffset("_BaseMap", new Vector2(st.z, st.w));
        AssetDatabase.CreateAsset(m, ApronMatPath);
        AssetDatabase.SaveAssets();
        log.AppendLine("앞면 재질 생성: " + ApronMatPath + " (원본 " + src.name + " 보존)");
        return m;
    }

    static void ClearHideFlags(GameObject go)
    {
        foreach (Transform t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.None;
    }

    static void CopyUrpCameraData(GameObject from, GameObject to)
    {
        foreach (Component c in from.GetComponents<Component>())
        {
            if (c == null || c.GetType().Name != "UniversalAdditionalCameraData") continue;
            Component dst = to.GetComponent(c.GetType());
            if (dst == null) dst = Undo.AddComponent(to, c.GetType());
            EditorUtility.CopySerialized(c, dst);
        }
    }
}
