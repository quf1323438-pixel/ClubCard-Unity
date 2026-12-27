using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Scene 기반 전투 배우 설치(scene-actors 소유). PM이 Edit Mode에서 실행하고 저장한다(이 도구는 씬을 저장하지 않는다).
// 순서: SceneCombatStageSetup.Install()(Rig·Spawn 생성) → SceneCombatActorSetup.Install() → 확인 후 저장.
// - PlayerSpawn / EnemySlot1~3에 CombatSceneActorSlot 추가(이미 있으면 값 보존).
// - 각 Spawn 자식으로 Edit Mode 프리뷰 모델 1개를 저장(EditorOnly 태그, stageLayer). 이미 있으면 재생성하지 않는다(수동 오프셋 보존).
// - Spawn Transform 자체(위치·회전·scale)는 건드리지 않는다(무대 설치 도구가 초기값을 굽고 사용자가 편집).
// - WorldView.sceneRig가 비어 있을 때만 연결. legacy 참조(worldCamera/worldRoot/worldImage/environment/composition)는 바꾸지 않는다.
//   Legacy 복구는 SceneCombatStageSetup.RestoreLegacy()(sceneRig=null)로 충분하다.
public static class SceneCombatActorSetup
{
    const string PreviewPrefix = "Preview_";

    [MenuItem("Tools/Combat3D/Scene Combat/Install Actor Slots + Previews (active scene)")]
    public static void InstallMenu() { Debug.Log(Install()); }

    [MenuItem("Tools/Combat3D/Scene Combat/Rebuild Actor Previews (keep offsets)")]
    public static void RebuildMenu() { Debug.Log(RebuildPreviews()); }

    [MenuItem("Tools/Combat3D/Scene Combat/Remove Actor Previews (keep offsets)")]
    public static void RemoveMenu() { Debug.Log(RemovePreviews()); }

    [MenuItem("Tools/Combat3D/Scene Combat/Report Actor Slots")]
    public static void ReportMenu() { Debug.Log(Report()); }

    public static string Install()
    {
        if (Application.isPlaying) throw new System.Exception("Play 중에는 설치하지 않습니다.");
        var log = new StringBuilder("SceneCombat 배우 설치(씬 저장 안 함)\n");
        CombatSceneRig rig; CombatWorldView world;
        if (!Find(log, out rig, out world)) return log.ToString();

        if (world.sceneRig == null)
        {
            Undo.RecordObject(world, "Link WorldView Rig");
            world.sceneRig = rig;
            EditorUtility.SetDirty(world);
            log.AppendLine("WorldView.sceneRig 연결(legacy 참조 무변경)");
        }
        else if (world.sceneRig != rig) log.AppendLine("경고: WorldView.sceneRig가 다른 Rig를 가리킴 — 변경하지 않음");

        FillObscuringGraphics(world, log);

        InstallSlot(rig, world, rig.playerSpawn, true, 0, log);
        if (rig.enemySlots == null || rig.enemySlots.Length != 3) log.AppendLine("경고: rig.enemySlots가 3개가 아님(무대 설치 먼저)");
        if (rig.enemySlots != null)
            for (int i = 0; i < rig.enemySlots.Length; i++) InstallSlot(rig, world, rig.enemySlots[i], false, i, log);

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        return log.ToString();
    }

    public static string RebuildPreviews()
    {
        if (Application.isPlaying) throw new System.Exception("Play 중에는 실행하지 않습니다.");
        var log = new StringBuilder("배우 프리뷰 재생성(오프셋 보존, 씬 저장 안 함)\n");
        CombatSceneRig rig; CombatWorldView world;
        if (!Find(log, out rig, out world)) return log.ToString();
        foreach (CombatSceneActorSlot slot in Slots(rig))
        {
            DestroyPreview(slot);
            MakePreview(rig, world, slot, log);
        }
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        return log.ToString();
    }

    public static string RemovePreviews()
    {
        if (Application.isPlaying) throw new System.Exception("Play 중에는 실행하지 않습니다.");
        var log = new StringBuilder("배우 프리뷰 제거(오프셋 보존, 씬 저장 안 함)\n");
        CombatSceneRig rig; CombatWorldView world;
        if (!Find(log, out rig, out world)) return log.ToString();
        foreach (CombatSceneActorSlot slot in Slots(rig)) { DestroyPreview(slot); log.AppendLine(slot.name + " 프리뷰 제거"); }
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        return log.ToString();
    }

    public static string Report()
    {
        var log = new StringBuilder("SceneCombat 배우 슬롯\n");
        CombatSceneRig rig; CombatWorldView world;
        if (!Find(log, out rig, out world)) return log.ToString();
        log.AppendLine("WorldView.sceneRig=" + (world.sceneRig != null ? world.sceneRig.name : "null") + " SceneBased=" + world.SceneBased);
        foreach (CombatSceneActorSlot slot in Slots(rig))
        {
            Vector3 p; Quaternion r; float s;
            slot.WorldPose(out p, out r, out s);
            log.AppendLine(slot.name + (slot.player ? " [P]" : " [E" + slot.index + "]") +
                " spawn pos=" + slot.transform.position.ToString("F2") + " yaw=" + slot.transform.eulerAngles.y.ToString("F1") +
                " scale=" + slot.transform.lossyScale.y.ToString("F2") + " | offset pos=" + slot.positionOffset.ToString("F2") +
                " rot=" + slot.rotationOffset.ToString("F1") + " x" + slot.scaleMultiplier.ToString("F2") +
                " | 최종 yaw=" + r.eulerAngles.y.ToString("F1") + " scale=" + s.ToString("F2") +
                " | preview=" + (slot.preview != null ? slot.preview.name + (slot.preview.gameObject.activeSelf ? "" : "(off)") : "없음"));
        }
        return log.ToString();
    }

    // Scene 모드에서 끌 기존 2D 배경 Graphic. 비어 있을 때만 채운다(수동 편집 보존).
    // 대상: BattleView/Background + BattleStageView.stageFull·backdrop·floor·apron·curtainLeft·curtainRight·valance. HUD·손패·커튼 overlay 제외.
    static void FillObscuringGraphics(CombatWorldView world, StringBuilder log)
    {
        if (world.sceneObscuringGraphics != null && world.sceneObscuringGraphics.Length > 0)
        { log.AppendLine("sceneObscuringGraphics 기존 " + world.sceneObscuringGraphics.Length + "개 유지"); return; }
        var list = new System.Collections.Generic.List<UnityEngine.UI.Graphic>();
        BattleStageView stage = world.stage;
        if (stage != null)
        {
            Transform t = stage.transform;
            while (t != null && t.name != "BattleView") t = t.parent;
            Transform bg = t != null ? t.Find("Background") : null;
            AddGraphic(list, bg != null ? bg.GetComponent<UnityEngine.UI.Graphic>() : null);
            if (bg == null) log.AppendLine("경고: BattleView/Background 없음");
            AddGraphic(list, stage.stageFull);
            AddGraphic(list, stage.backdrop);
            AddGraphic(list, stage.floor);
            AddGraphic(list, stage.apron);
            AddGraphic(list, stage.curtainLeft);
            AddGraphic(list, stage.curtainRight);
            AddGraphic(list, stage.valance);
        }
        else log.AppendLine("경고: WorldView.stage 없음 — 배경 Graphic 미설정");
        Undo.RecordObject(world, "Scene Obscuring Graphics");
        world.sceneObscuringGraphics = list.ToArray();
        EditorUtility.SetDirty(world);
        var names = new StringBuilder();
        foreach (var g in list) names.Append(g.name).Append(' ');
        log.AppendLine("sceneObscuringGraphics " + list.Count + "개: " + names);
    }

    static void AddGraphic(System.Collections.Generic.List<UnityEngine.UI.Graphic> list, UnityEngine.UI.Graphic g)
    {
        if (g != null && !list.Contains(g)) list.Add(g);
    }

    // ── 내부 ──
    static bool Find(StringBuilder log, out CombatSceneRig rig, out CombatWorldView world)
    {
        rig = Object.FindAnyObjectByType<CombatSceneRig>(FindObjectsInactive.Include);
        world = Object.FindAnyObjectByType<CombatWorldView>(FindObjectsInactive.Include);
        if (rig == null) { log.AppendLine("실패: CombatSceneRig 없음 → SceneCombatStageSetup.Install() 먼저"); return false; }
        if (world == null) { log.AppendLine("실패: CombatWorldView 없음"); return false; }
        return true;
    }

    static System.Collections.Generic.IEnumerable<CombatSceneActorSlot> Slots(CombatSceneRig rig)
    {
        CombatSceneActorSlot s = rig.playerSpawn != null ? rig.playerSpawn.GetComponent<CombatSceneActorSlot>() : null;
        if (s != null) yield return s;
        if (rig.enemySlots == null) yield break;
        for (int i = 0; i < rig.enemySlots.Length; i++)
        {
            s = rig.enemySlots[i] != null ? rig.enemySlots[i].GetComponent<CombatSceneActorSlot>() : null;
            if (s != null) yield return s;
        }
    }

    static void InstallSlot(CombatSceneRig rig, CombatWorldView world, Transform spawn, bool player, int index, StringBuilder log)
    {
        if (spawn == null) { log.AppendLine("경고: " + (player ? "PlayerSpawn" : "EnemySlot" + (index + 1)) + " 없음"); return; }
        CombatSceneActorSlot slot = spawn.GetComponent<CombatSceneActorSlot>();
        if (slot == null)
        {
            slot = Undo.AddComponent<CombatSceneActorSlot>(spawn.gameObject);
            slot.player = player;
            slot.index = index;
            slot.previewKind = player ? (int)CharacterClass.Mage : (int)DefaultEnemyKind(index);
            log.AppendLine(spawn.name + ": 슬롯 컴포넌트 추가");
        }
        else
        {
            Undo.RecordObject(slot, "Scene Actor Slot");
            slot.player = player; slot.index = index; // 번호만 Rig 기준으로 정정. 오프셋·프리뷰 종류는 보존
            log.AppendLine(spawn.name + ": 기존 슬롯 유지(오프셋 " + slot.positionOffset.ToString("F2") + " / " + slot.rotationOffset.ToString("F1") + " / x" + slot.scaleMultiplier.ToString("F2") + ")");
        }
        EditorUtility.SetDirty(slot);
        if (slot.preview == null) slot.preview = FindExistingPreview(spawn);
        if (slot.preview == null) MakePreview(rig, world, slot, log);
        else
        {
            CombatStageEnvironment.SetLayerRecursive(slot.preview.gameObject, rig.stageLayer);
            log.AppendLine(spawn.name + ": 기존 프리뷰 유지 " + slot.preview.name);
        }
    }

    // 짝손이·팻말잡이·광대 (기존 기본 scale 0.72/0.72/0.76 배치와 같은 순서)
    static MonsterKind DefaultEnemyKind(int index)
    {
        switch (index)
        {
            case 0: return MonsterKind.PairHand;
            case 1: return MonsterKind.SignHolder;
            default: return MonsterKind.Clown;
        }
    }

    static Transform FindExistingPreview(Transform spawn)
    {
        for (int i = 0; i < spawn.childCount; i++)
            if (spawn.GetChild(i).name.StartsWith(PreviewPrefix)) return spawn.GetChild(i);
        return null;
    }

    static void MakePreview(CombatSceneRig rig, CombatWorldView world, CombatSceneActorSlot slot, StringBuilder log)
    {
        GameObject prefab = slot.player ? PlayerPrefab(world, (CharacterClass)slot.previewKind) : MonsterPrefab(world, (MonsterKind)slot.previewKind);
        if (prefab == null) { log.AppendLine(slot.name + ": 프리뷰 프리팹 없음(WorldView 프리팹 필드 확인)"); return; }
        GameObject go = PrefabUtility.InstantiatePrefab(prefab, slot.gameObject.scene) as GameObject;
        if (go == null) go = Object.Instantiate(prefab);
        Undo.RegisterCreatedObjectUndo(go, "Create Actor Preview");
        go.name = PreviewPrefix + prefab.name;
        go.transform.SetParent(slot.transform, false);
        go.transform.localPosition = slot.positionOffset;
        go.transform.localRotation = slot.LocalRotation;
        go.transform.localScale = Vector3.one * slot.SafeScaleMultiplier;
        go.tag = "EditorOnly"; // 빌드에서 제외. 런타임 위치는 슬롯 오프셋 값으로 동일하게 재현
        CombatStageEnvironment.SetLayerRecursive(go, rig.stageLayer);
        Undo.RecordObject(slot, "Link Actor Preview");
        slot.preview = go.transform;
        EditorUtility.SetDirty(slot);
        log.AppendLine(slot.name + ": 프리뷰 생성 " + go.name);
    }

    static void DestroyPreview(CombatSceneActorSlot slot)
    {
        Transform p = slot.preview != null ? slot.preview : FindExistingPreview(slot.transform);
        if (p != null) Undo.DestroyObjectImmediate(p.gameObject);
        Undo.RecordObject(slot, "Unlink Actor Preview");
        slot.preview = null;
        EditorUtility.SetDirty(slot);
    }

    static GameObject PlayerPrefab(CombatWorldView w, CharacterClass job)
    {
        switch (job)
        {
            case CharacterClass.Warrior: return w.warriorPrefab;
            case CharacterClass.Archer: return w.archerPrefab;
            default: return w.magePrefab;
        }
    }

    static GameObject MonsterPrefab(CombatWorldView w, MonsterKind kind)
    {
        switch (kind)
        {
            case MonsterKind.PairHand: return w.pairHandPrefab;
            case MonsterKind.SignHolder: return w.signHolderPrefab;
            case MonsterKind.Clown: return w.clownPrefab;
        }
        return w.practicePrefab;
    }
}
