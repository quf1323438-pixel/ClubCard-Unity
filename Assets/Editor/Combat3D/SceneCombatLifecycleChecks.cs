using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

// PM 전용 Play 검사(scene-presentation 작성). 실행·판정은 PM. 소스 동결 상태에서 읽기 위주.
// 픽스처 변경(명시): 실행 시 테스트 모험을 새로 시작(CompositionSpotlightChecks.NewBattle)하고
//   적 슬롯을 SetupKind/HideSlot으로 바꾸며 Spawn Transform을 잠시 옮긴다. Spawn은 finally에서 원복한다.
//   일반 플레이 중인 모험에서는 실행하지 않는다.
public static class SceneCombatLifecycleChecks
{
    const int WarriorJob = 2; // CharacterClass enum 값(전사2/마법사3/궁수4). UI 인덱스 아님.

    public static async Task<string> Run()
    {
        if (!Application.isPlaying) return "FAIL: Play 필요";
        var log = new List<string>();
        int fail = 0;
        Action<bool, string> check = (ok, msg) => { log.Add((ok ? "PASS " : "FAIL ") + msg); if (!ok) fail++; };

        // ── 0) 전투 준비(실제 전환) ──
        await CompositionSpotlightChecks.NewBattle(WarriorJob);
        var d = UnityEngine.Object.FindAnyObjectByType<CombatPresentationDirector>();
        var world = d.world;
        check(world.SceneBased, "world.SceneBased");
        check(world.ViewRect == null, "ViewRect null(직접 출력)");
        check(world.Camera != null && world.Camera.targetTexture == null, "battleCamera targetTexture null");
        await CompositionSpotlightChecks.Slots(3, 0); // 픽스처: 짝손이/팻말잡이/광대
        var rig = world.sceneRig;

        // ── 1) Spawn 이동: 모델·타겟 영역·표찰이 따라오는지 ──
        var m0 = (BattleMonster)d.battle.enemies[0];
        var view0 = d.stage != null ? d.stage.monsters.FirstOrDefault(v => v != null && v.monster == m0) : null; // 표찰은 StagePlates 아래(몬스터 자식 아님)
        Transform spawn0 = rig.GetSpawn(false, 0);
        Vector3 savedPos = spawn0.position;
        Quaternion savedRot = spawn0.rotation;
        try
        {
            var a0 = world.FindActor(m0);
            var area0 = m0.GetComponentInChildren<CombatSceneTargetArea>(true);
            check(a0 != null && area0 != null, "슬롯0 actor/targetArea 존재");
            if (a0 != null && area0 != null)
            {
                Vector3 actorBefore = a0.transform.position;
                Vector3 areaBefore = area0.rectTransform.position;
                Vector3 plateBefore = view0 != null && view0.infoPlate != null ? view0.infoPlate.position : Vector3.zero;
                Vector3 move = rig.transform.right * 0.6f;
                spawn0.position = savedPos + move;
                await Frames(2);
                float actorMoved = Vector3.Distance(a0.transform.position, actorBefore);
                check(actorMoved > 0.5f, "Spawn 이동 → 모델 이동 " + actorMoved.ToString("0.00") + "m");
                check(Vector3.Distance(area0.rectTransform.position, areaBefore) > 1f && area0.Active, "Spawn 이동 → 타겟 영역 이동·활성");
                if (view0 != null && view0.infoPlate != null)
                    check(Vector3.Distance(view0.infoPlate.position, plateBefore) > 1f, "Spawn 이동 → 표찰 이동");
                Bounds wb = a0.WorldBounds();
                check(Mathf.Abs(wb.center.x - (actorBefore.x + move.x)) < 1.5f, "모델 bounds 중심 추종 " + wb.center.ToString("F2"));

                // 카메라 뒤
                Camera cam = world.Camera;
                spawn0.position = cam.transform.position - cam.transform.forward * 3f;
                await Frames(2);
                check(!area0.Active, "카메라 뒤 → 타겟 영역 off");
                check(PlatesHidden(view0), "카메라 뒤 → 표찰 숨김");

                // 화면 밖(옆)
                spawn0.position = savedPos + cam.transform.right * 60f;
                await Frames(2);
                check(!area0.Active, "화면 밖 → 타겟 영역 off");
                check(PlatesHidden(view0), "화면 밖 → 표찰 숨김");
            }
        }
        finally
        {
            spawn0.SetPositionAndRotation(savedPos, savedRot);
        }
        await Frames(2);
        var restored = world.FindActor(m0);
        var restoredArea = m0.GetComponentInChildren<CombatSceneTargetArea>(true);
        check(restored != null && restoredArea != null && restoredArea.Active && !PlatesHidden(view0), "Spawn 원복 → 영역·표찰 복귀");

        // ── 2) life 교체/HideSlot: 이전 actor 선택 불가 ──
        var m1 = (BattleMonster)d.battle.enemies[1];
        var oldActor = world.FindActor(m1);
        int oldLife = m1.life;
        m1.SetupKind(MonsterKind.Clown, d.battle.monsterStats); // 픽스처: 슬롯1 종류 변경(life 증가)
        await StageLightingChecks.Wait(() => Synced(world, m1), "slot1 new life actor", 10000);
        var newActor = world.FindActor(m1);
        check(m1.life != oldLife, "SetupKind → life " + oldLife + "→" + m1.life);
        check(oldActor == null || !world.IsAlive(oldActor), "구 actor IsAlive=false");
        check(newActor != null && newActor != oldActor && newActor.Life == m1.life, "새 actor life 일치");
        d.battle.SelectedTarget = m1;
        if (newActor != null && d.spotlights != null && d.spotlights.isActiveAndEnabled && d.spotlights.selectionSpot)
            await StageLightingChecks.Wait(() => d.spotlights.SelectedKey == newActor.ActorId + ":" + m1.life, "selection key synced", 10000);
        else await Frames(3);
        string key = d.spotlights != null ? d.spotlights.SelectedKey : "";
        check(oldActor == null || key != oldActor.ActorId + ":" + oldLife, "선택 조명 키가 구 life 아님(" + key + ")");

        var m2 = (BattleMonster)d.battle.enemies[2];
        var area2 = m2.GetComponentInChildren<CombatSceneTargetArea>(true);
        m2.HideSlot(); // 픽스처: 슬롯2 퇴장
        await StageLightingChecks.Wait(() => world.FindActor(m2) == null, "slot2 actor cleared", 10000);
        await Frames(2); // 타겟 영역 LateUpdate 반영
        check(world.FindActor(m2) == null, "HideSlot → FindActor null");
        check(!m2.IsAvailable(), "HideSlot → IsAvailable false");
        check(area2 == null || !area2.isActiveAndEnabled || !area2.Active, "HideSlot → 타겟 영역 off");
        d.battle.SelectedTarget = null;

        // ── 3) 실제 전환 3회: 개수 안정성(프리뷰 포함 전체 개수, 비교 기록) ──
        var counts = new List<string>();
        for (int round = 0; round < 3; round++)
        {
            await CompositionSpotlightChecks.NewBattle(WarriorJob);
            await StageLightingChecks.Wait(() => d.world.PlayerActor() != null &&
                d.battle.enemies.OfType<BattleMonster>().Where(m => m.IsAvailable()).All(m => Synced(d.world, m)), "round actors synced", 10000);
            await Frames(2); // 직전 life 정리(Destroy) 반영
            counts.Add(Counts(d));
        }
        log.Add("COUNT r1: " + counts[0]);
        log.Add("COUNT r2: " + counts[1]);
        log.Add("COUNT r3: " + counts[2]);
        check(counts[1] == counts[2], "개수 r2==r3 안정(재진입 누적 없음)");

        // ── 4) 복귀 상태 ──
        await StageLightingChecks.Wait(() => !d.IsBusy, "idle");
        Camera c = world.Camera;
        check(Vector3.Distance(c.transform.position, world.BaseWorldPosition) < 0.001f, "카메라 위치 = Home");
        check(Quaternion.Angle(c.transform.rotation, world.BaseWorldRotation) < 0.05f, "카메라 회전 = Home");
        check(Mathf.Abs(c.fieldOfView - world.BaseFov) < 0.01f, "FOV = BaseFov");
        check(Mathf.Approximately(Time.timeScale, 1f), "timeScale 1");
        check(d.stage == null || !d.stage.PresentationLocked, "연출 잠금 해제");
        check(!d.HasPendingCard && !d.InCloseup && !d.WindupPending, "예약/클로즈업/windup 없음");

        return (fail == 0 ? "PASS" : "FAIL " + fail) + "\n" + string.Join("\n", log);
    }

    // 슬롯 모델이 현재 life/kind로 생성됨(테스트 동기 조건).
    static bool Synced(CombatWorldView world, BattleMonster m)
    {
        var a = world.FindActor(m);
        return a != null && a.Life == m.life && a.Kind == (int)m.kind;
    }

    static bool PlatesHidden(BattleActorView v)
    {
        if (v == null) return true;
        bool info = v.infoPlate == null || !v.infoPlate.gameObject.activeInHierarchy;
        bool intent = v.intentPlate == null || !v.intentPlate.gameObject.activeInHierarchy;
        return info && intent;
    }

    // 프리뷰 포함 전체 개수(비활성 포함). 숫자 비교·기록용.
    static string Counts(CombatPresentationDirector d)
    {
        var all = FindObjectsInactiveInclude<CombatActor3D>();
        int live = all.Count(a => d.world.IsAlive(a));
        int lights = FindObjectsInactiveInclude<Light>().Length;
        int beams = FindObjectsInactiveInclude<CombatSpotlightBeam>().Length;
        int materials = Resources.FindObjectsOfTypeAll<Material>().Length;
        int rts = Resources.FindObjectsOfTypeAll<RenderTexture>().Count(r => r.name == "Combat3D_RT");
        int areas = FindObjectsInactiveInclude<CombatSceneTargetArea>().Length;
        string spot = d.spotlights != null ? " pool " + d.spotlights.PoolSize + " beamRes " + d.spotlights.BeamResourceCount : "";
        return "actor " + all.Length + "(live " + live + ") light " + lights + " beam " + beams + " area " + areas +
               " material " + materials + " Combat3D_RT " + rts + spot;
    }

    static T[] FindObjectsInactiveInclude<T>() where T : UnityEngine.Object
    {
        return UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
    }

    static async Task Frames(int n)
    {
        for (int i = 0; i < n; i++)
        {
            int f = Time.frameCount;
            await StageLightingChecks.Wait(() => Time.frameCount > f, "frame");
        }
    }
}
