#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// 대표 통합 검증. 전투가 시작되고 드로우가 끝난 Play Mode에서 실행한다.
// 카드/HP/턴을 바꾸지 않고 모달·연출 입력 잠금과 표시 참조를 확인한다.
public static class BattleUiChecks
{
    public static string Run()
    {
        if (!Application.isPlaying) throw new Exception("Play Mode에서 실행하세요.");
        var hud = UnityEngine.Object.FindAnyObjectByType<BattleHudView>();
        var stage = UnityEngine.Object.FindAnyObjectByType<BattleStageView>();
        if (hud == null || stage == null || !hud.turns.IsBattleRunning || hud.hand.IsDrawing)
            throw new Exception("전투 시작 후 드로우 완료를 기다리세요.");
        var results = new List<string>();
        Action<bool, string> check = (ok, name) => {
            results.Add((ok ? "PASS " : "FAIL ") + name);
            if (!ok) throw new Exception(string.Join("\n", results));
        };
        var deck = hud.database.CurrentDeck;
        var before = deck.drawPile.Concat(deck.handCards).Concat(deck.discardPile).Concat(deck.exhaustPile).ToArray();
        int turn = hud.turns.TurnNumber;
        float health = hud.battle.Health;
        int mana = hud.battle.Mana;
        var input = hud.GetComponent<BattleUiInput>();
        check(input != null && input.ui == hud.ui, "Space 입력 연결");
        check(hud.hand.CanUseCards() && hud.ui.CanEndTurn(), "일반 플레이어 입력");
        check(hud.modalCanvas != null && hud.modalCanvas.overrideSorting && hud.modalCanvas.sortingOrder == 500, "실제 모달 Canvas 정렬 500");
        try
        {
            hud.OpenDrawPile();
            check(hud.IsModalOpen && hud.modalBlocker.activeInHierarchy, "뽑기 목록과 블로커 열림");
            check(!hud.hand.CanUseCards() && !hud.ui.CanEndTurn(), "더미 모달 뒤 카드/턴 종료 차단");
            check(!input.TrySpaceEndTurn(), "더미 모달 Space 거절");
            hud.CloseTopModal();
            check(!hud.IsModalOpen && hud.hand.CanUseCards(), "더미 닫기 입력 복구");
            hud.OpenDiscardPile();
            check(hud.OpenPile == BattleHudView.PileKind.Discard, "버린 카드 목록");
            hud.CloseTopModal();
            hud.OpenExhaustPile();
            check(hud.OpenPile == BattleHudView.PileKind.Exhaust, "소멸 카드 목록");
            hud.CloseTopModal();
            Transform home = hud.settingsPanel.transform.parent;
            hud.OpenSettings();
            check(hud.settingsPanel.activeInHierarchy && hud.IsModalOpen, "기존 설정 화면 재사용");
            check(!hud.hand.CanUseCards() && !input.TrySpaceEndTurn(), "설정 뒤 카드/Space 차단");
            hud.CloseTopModal();
            check(hud.settingsPanel.transform.parent == home && !hud.settingsPanel.activeSelf && hud.hand.CanUseCards(), "설정 원래 부모/입력 복구");
            stage.SetPresentationLock(true);
            check(!hud.hand.CanUseCards() && !hud.ui.CanEndTurn(), "연출 잠금 공통 입력 차단");
            stage.SetPresentationLock(false);
            stage.SetHudVisible(false);
            check(hud.hudGroup.alpha == 0 && !hud.hand.CanUseCards() && stage.plateGroup.alpha == 0, "HUD/표찰 숨김 및 입력 잠금");
            stage.SetHudVisible(true);
            check(hud.hand.CanUseCards(), "HUD 복구 입력");
            check(!hud.mapButton.interactable, "전투 중 지도 탈출 비활성");
            check(hud.battle.Health == health && hud.battle.Mana == mana && hud.turns.TurnNumber == turn, "모달/연출 제어로 HP/마나/턴 유지");
            var after = deck.drawPile.Concat(deck.handCards).Concat(deck.discardPile).Concat(deck.exhaustPile).ToArray();
            check(before.SequenceEqual(after), "더미 열람 순서/실제 객체 보존");
            check(stage.monsters.Count == hud.battle.enemies.Count && stage.monsters.All(a => a.monster != null && a.infoPlate != null && a.intentPlate != null), "적 슬롯별 표찰 참조");
            check(stage.monsters.All(a => a.monster.selection == null), "큰 단색 선택 덮개 제거");
            check(UnityEngine.Object.FindObjectsByType<UnityEngine.EventSystems.EventSystem>(FindObjectsSortMode.None).Length == 1, "EventSystem 하나");
        }
        finally
        {
            hud.CloseAllModals();
            stage.SetPresentationLock(false);
            stage.SetHudVisible(true);
        }
        return string.Join("\n", results);
    }
}
#endif
