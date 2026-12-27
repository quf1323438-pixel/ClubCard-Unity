using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// 턴 진행만 담당한다. 카드 효과 계산은 기존 카드 시스템이 처리한다.
public class TurnManager : MonoBehaviour
{
    public HandManager hand;
    public BattleContext battle;
    public BattleUI ui;
    public StageManager stage;
    public float enemyActionDelay = 0.7f;
    // 3D 연출(선택). 비어 있거나 꺼져 있으면 기존 동작과 같다.
    public CombatPresentationDirector presentation;
    [Tooltip("연출 Busy 대기 하한 예산(unscaled 초). 실제 상한 = max(이 값, Director BusyDeadline+0.5). 몬스터 클로즈업(약2.3s)이 잘리지 않게.")]
    public float presentationWaitLimit = 4f;

    public bool IsBattleRunning { get; private set; }
    public int TurnNumber { get; private set; }
    public BattleResult Result { get; private set; }
    // 웨이브: 첫 방(floor 0)은 BattleContext.firstBattleWaves(기본3), 그 외 전투는 1웨이브.
    public int WaveIndex { get; private set; }
    public int WaveCount { get; private set; }
    public bool UsesFirstBattleWaves { get; private set; }
    private bool endTurnRequested;
    private bool resultRequested;
    private BattleResult requestedResult;
    private Coroutine monsterRoutine;
    // 웨이브 전환 커튼 진행 중(요청~열림). 이 동안 Update는 전투 진행을 멈춘다.
    private bool waveTransitionPending;
    public bool WaveTransitionPending { get { return waveTransitionPending; } }

    public void StartBattle()
    {
        if (IsBattleRunning) return;
        endTurnRequested = resultRequested = false;
        TurnNumber = 0;
        WaveIndex = 0;
        UsesFirstBattleWaves = stage != null && stage.CurrentRoom != null && stage.CurrentRoom.floor == 0
            && battle.firstBattleWaves != null && battle.firstBattleWaves.Count > 0;
        WaveCount = UsesFirstBattleWaves ? battle.firstBattleWaves.Count : 1;
        battle.encounterFloor = stage != null && stage.CurrentRoom != null ? stage.CurrentRoom.floor : 0;
        battle.bossEncounter = stage != null && stage.CurrentRoom != null && stage.CurrentRoom.type == RoomType.Boss;
        if (!battle.progressiveEncounters || UsesFirstBattleWaves) battle.PrepareEnemies();
        else battle.PrepareWave(battle.ProgressionWave(battle.encounterFloor,battle.bossEncounter));
        if (UsesFirstBattleWaves) battle.PrepareWave(battle.firstBattleWaves[0]);
        // 전투 스테이지 시작에서만 덱·전투 상태를 초기화한다. 웨이브 사이에는 부르지 않는다.
        hand.BeginStage();
        IsBattleRunning = true;
        ui.HideResult();
        StartPlayerTurn();
    }

    void Update()
    {
        if (!IsBattleRunning) return;
        // 웨이브 커튼이 닫히는 중/열리는 중: 다음 웨이브 교체는 커튼 swap에서 1회만 한다.
        if (waveTransitionPending) return;
        // Busy 경계: 연출이 진행 중이면 전투 종료·웨이브 전환·턴 종료를 보류한다(요청은 유지).
        // Director는 하드 타임아웃으로 반드시 Busy를 푼다.
        if (PresentationBusy()) return;
        // 카드 사용과 버린 더미 정리가 끝난 다음 프레임 처리 지점에서 요청을 받는다.
        if (CheckBattleEnd()) return;
        // 플레이어 턴 중 웨이브를 정리했으면 카드 처리가 끝난 이 지점에서 다음 웨이브로 간다.
        if (monsterRoutine == null && WaveCleared())
        {
            RequestNextWave();
            return;
        }
        if (hand.CurrentTurn == BattleTurn.Player && hand.RulesAllowCardUse() && !hand.InputBlocked && hand.RemainingHandCount == 0) endTurnRequested = true;
        if (endTurnRequested)
        {
            endTurnRequested = false;
            EndPlayerTurn();
        }
    }

    void StartPlayerTurn()
    {
        if (!IsBattleRunning || CheckBattleEnd()) return;
        TurnNumber++;
        // 전투 스테이지 첫 턴만 마나3. 다음 웨이브의 턴은 일반 턴처럼 +1(상한8).
        battle.RefillMana(TurnNumber == 1);
        hand.ChangeTurn(BattleTurn.Player);
    }

    // 규칙 게이트만 본다(F1). 입력 잠금(모달·연출)은 버튼/Space 쪽 BattleUI.CanEndTurn이 막는다.
    public void RequestEndPlayerTurn()
    {
        if (!IsBattleRunning || hand.CurrentTurn != BattleTurn.Player || monsterRoutine != null || waveTransitionPending) return;
        endTurnRequested = true;
    }

    void EndPlayerTurn()
    {
        if (!IsBattleRunning || hand.CurrentTurn != BattleTurn.Player || monsterRoutine != null) return;
        if (!hand.ChangeTurn(BattleTurn.Monster)) return;
        GameAudio.TurnEnd();
        if (!CheckBattleEnd()) monsterRoutine = StartCoroutine(MonsterTurn());
    }

    IEnumerator MonsterTurn()
    {
        // 턴 시작 때 살아 있던 몬스터만 행동한다. 이번 턴에 소환된 몬스터는 다음 턴부터 행동한다[임시].
        // 슬롯 객체는 소환 때 재사용되므로 생애 번호도 함께 기록한다.
        List<BattleMonster> actors = new List<BattleMonster>();
        List<int> lives = new List<int>();
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster enemy = battle.enemies[i] as BattleMonster;
            if (enemy != null && enemy.Health > 0) { actors.Add(enemy); lives.Add(enemy.life); }
        }
        for (int i = 0; i < actors.Count; i++)
        {
            // 대기 중 전투가 끝나면 EndBattle/CancelBattle에서 이 코루틴을 중단한다.
            yield return new WaitForSeconds(enemyActionDelay);
            if (!IsBattleRunning || CheckBattleEnd()) yield break;
            if (WaveCleared()) break;
            if (actors[i].IsSameLife(lives[i]) && presentation != null && presentation.BeginEnemyWindup(actors[i]))
            {
                // 공격 행동: 공격 모션의 타격 시점까지 기다린 뒤 아래에서 Act()를 한 번만 부른다.
                float limit = WaitLimit();
                while (presentation.WindupPending && Time.unscaledTime < limit) yield return null;
                if (!IsBattleRunning) yield break;
                // 대기 상한에 걸렸는데 접촉 전이면: 클로즈업을 먼저 정리한 뒤 Act(접촉 전 화면에서 HP가 먼저 줄지 않게, 다음 적과 겹치지 않게).
                if (presentation.WindupPending) presentation.CancelPresentation("windup 대기 상한");
                if (!actors[i].IsSameLife(lives[i])) presentation.CancelPresentation("windup 중 개체 변경");
            }
            if (actors[i].IsSameLife(lives[i]))
            {
                // Act()는 행동당 1회: 패턴·다단 타격 수·DOT/기절/브레이크 감소는 원본 그대로. 연출은 전후 비교만.
                if (presentation != null) presentation.NotifyEnemyActing(actors[i]);
                actors[i].Act();
                if (presentation != null) presentation.NotifyEnemyActed(actors[i]);
                // 연출이 꺼져 있으면 프레임을 추가로 소비하지 않는다(기존 타이밍 유지).
                if (PresentationBusy()) yield return WaitPresentation();
            }
            if (!IsBattleRunning) yield break;
            if (CheckBattleEnd()) yield break;
            if (WaveCleared()) break;
        }
        monsterRoutine = null;
        // 다른 전환에 거절돼도 Update가 다음 프레임에 다시 요청한다(WaveCleared 유지).
        if (WaveCleared()) RequestNextWave();
        else StartPlayerTurn();
    }

    public void RequestEndBattle(BattleResult result)
    {
        if (!IsBattleRunning || resultRequested) return;
        resultRequested = true;
        requestedResult = result;
    }

    bool CheckBattleEnd()
    {
        // 패배를 먼저 검사한다. 퇴출된 적은 살아 있으므로 승리로 계산하지 않는다.
        if (battle.Health <= 0) { EndBattle(BattleResult.Defeat); return true; }
        if (resultRequested) { EndBattle(requestedResult); return true; }
        // 마지막 웨이브까지 모두 쓰러뜨렸을 때만 승리(보상은 이때 1회).
        if (battle.AllEnemiesDead() && WaveIndex + 1 >= WaveCount) { EndBattle(BattleResult.Victory); return true; }
        return false;
    }

    // 현재 웨이브의 적이 모두 쓰러졌고 다음 웨이브가 남아 있다.
    public bool WaveCleared()
    {
        return IsBattleRunning && WaveIndex + 1 < WaveCount && battle.AllEnemiesDead();
    }

    // 웨이브 전환: 커튼이 완전히 닫힌 뒤 StartNextWave를 정확히 1회. 커튼이 없거나 꺼져 있으면 즉시(기존 타이밍).
    void RequestNextWave()
    {
        if (waveTransitionPending) return;
        waveTransitionPending = true;
        bool accepted = CurtainTransition.Request(this, SwapToNextWave,
            ran => waveTransitionPending = false, "웨이브 " + (WaveIndex + 2) + "/" + WaveCount);
        if (!accepted) waveTransitionPending = false;
    }

    void SwapToNextWave()
    {
        // 닫히는 동안 전투가 끝났거나(취소·비활성) 탈출 요청이 들어왔으면 웨이브를 세우지 않는다.
        if (!IsBattleRunning || resultRequested || !WaveCleared()) return;
        StartNextWave();
    }

    // 다음 웨이브: HP·덱·소멸 카드·플레이어 상태는 그대로 두고 적만 새로 세운 뒤 새 플레이어 턴.
    // BeginStage/ResetStage/ResetForStage/ResetPlayer를 부르지 않는다.
    void StartNextWave()
    {
        endTurnRequested = false;
        // 플레이어 턴 중에 정리했으면 일반 턴 종료 처리(턴 종료 효과·손패 버림)를 한 번 한다. 적 행동은 없다.
        if (hand.CurrentTurn == BattleTurn.Player) hand.ChangeTurn(BattleTurn.Monster);
        WaveIndex++;
        battle.PrepareWave(battle.firstBattleWaves[WaveIndex]);
        Debug.Log("웨이브 " + (WaveIndex + 1) + "/" + WaveCount + " 시작");
        StartPlayerTurn();
    }

    void EndBattle(BattleResult result)
    {
        if (!IsBattleRunning) return;
        Result = result;
        CancelBattle();
        // 마지막 방은 결과 화면에서 모험 완료를 확정한다.
        if (result != BattleResult.Defeat && stage.CurrentRoom != null && stage.CurrentRoom.type == RoomType.Boss)
            stage.CompleteRoom();
        ui.ShowResult(result);
        GameAudio.PlayBattleResult(result, stage != null && stage.RunCompleted);
    }

    bool PresentationBusy()
    {
        return presentation != null && presentation.IsBusy;
    }

    // 연출 마감(BusyDeadline) 뒤 0.5초까지는 기다린다. 긴 타이밍 값이 대기 상한에 먼저 잘리지 않게.
    float WaitLimit()
    {
        float own = Time.unscaledTime + presentationWaitLimit;
        return presentation != null ? Mathf.Max(own, presentation.BusyDeadline + 0.5f) : own;
    }

    IEnumerator WaitPresentation()
    {
        float limit = WaitLimit();
        while (PresentationBusy() && Time.unscaledTime < limit) yield return null;
        if (PresentationBusy()) presentation.CancelPresentation("TurnManager 대기 상한");
    }

    public void CancelBattle()
    {
        // 전투 종료·탈출·씬 비활성: 카메라·입력 잠금·timeScale을 먼저 되돌린다.
        if (presentation != null) presentation.CancelPresentation("전투 종료");
        // 이 TurnManager 소유 전환(웨이브)만 취소한다. 지도 복귀/새 모험 등 외부 전환의 swap 안에서 불려도 그 전환은 건드리지 않고,
        // 자기 웨이브 swap 안(StartNextWave→EndBattle)에서 불리면 교체는 유지된다(CurtainTransition.Cancel 규칙).
        CurtainTransition.Cancel(this, "전투 종료");
        waveTransitionPending = false;
        IsBattleRunning = false;
        endTurnRequested = resultRequested = false;
        if (monsterRoutine != null)
        {
            StopCoroutine(monsterRoutine);
            monsterRoutine = null;
        }
        if (hand != null) hand.FinishBattle();
    }

    // 결과 확인: 다음 화면 전환은 StageManager가 커튼 뒤에서 1회 처리한다. 전환 중 중복 클릭은 거절.
    public void ConfirmResult()
    {
        if (IsBattleRunning || CurtainTransition.IsBusyAny) return;
        if (Result == BattleResult.Defeat || stage.RunCompleted) stage.StartNewRun(hand.SelectedJob);
        else stage.ReturnFromBattle();
    }

    void OnDisable()
    {
        CancelBattle();
    }
}

public enum BattleResult { Victory, Defeat, Escape }
