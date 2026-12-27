using UnityEngine;

// 표시와 버튼 입력만 담당한다. 턴 전환 규칙은 TurnManager에 있다.
public class BattleUI : MonoBehaviour
{
    public TurnManager turns;
    public BattleContext battle;
    public HandManager hand;
    public CardDatabase database;
    public TMPro.TMP_Text status;
    public TMPro.TMP_Text turnLabel;
    public UnityEngine.UI.Button endTurnButton;
    public GameObject resultPanel;
    public TMPro.TMP_Text resultTitle;
    public TMPro.TMP_Text resultDescription;
    public TMPro.TMP_Text resultButtonLabel;
    // 새 HUD. 비어 있으면 이전 텍스트 UI만으로 동작한다.
    public BattleHudView hud;
    private CardEffectResolver effects;

    void Awake()
    {
        if (battle != null) effects = battle.GetComponent<CardEffectResolver>();
    }

    // 턴 종료 버튼과 Space가 함께 쓰는 조건. 턴 규칙은 TurnManager/HandManager가 판정한다.
    public bool CanEndTurn()
    {
        return turns.IsBattleRunning && hand.CanUseCards() && (hud == null || hud.InputAllowed);
    }

    void Update()
    {
        if (endTurnButton != null) endTurnButton.interactable = CanEndTurn();
        if (!turns.IsBattleRunning) return;
        // 이전 텍스트 상태 표시는 개발용 패널에서만 갱신한다.
        if (turnLabel == null || status == null || !status.gameObject.activeInHierarchy) return;
        string phase = "몬스터 턴";
        if (hand.CurrentTurn == BattleTurn.Player)
            phase = hand.IsDrawing ? "카드 뽑는 중" : "플레이어 턴";
        string wave = turns.WaveCount > 1 ? "웨이브 " + (turns.WaveIndex + 1) + "/" + turns.WaveCount + " · " : "";
        turnLabel.text = wave + turns.TurnNumber + "턴 · " + phase;
        Deck deck = database.CurrentDeck;
        status.text = "체력 " + battle.Health.ToString("0.#") + "/" + battle.MaxHealth +
            "   방어 " + battle.Block + "   마나 " + battle.Mana + "/" + battle.maxMana +
            "\n뽑기 " + deck.drawPile.Count + "   손패 " + deck.handCards.Count + "/" + hand.HandLimit +
            "   버린 카드 " + deck.discardPile.Count + "   소멸 " + deck.exhaustPile.Count +
            PassiveText();
    }

    // 직업 패시브의 현재 상태를 한 줄로 보여준다.
    string PassiveText()
    {
        if (effects == null) return "";
        PlayerPassives p = effects.passives;
        switch (hand.SelectedJob)
        {
            case CharacterClass.Warrior:
                return "\n기세 " + effects.momentum + (p.battleCryReady ? "   반격 준비" : "");
            case CharacterClass.Mage:
                return "\n이번 턴 주문 " + p.spellsThisTurn + "   피의 주문 " + p.bloodCastsThisTurn + "/" + p.bloodCastPerTurn;
            case CharacterClass.Archer:
                BattleMonster prey = effects.prey as BattleMonster;
                return "\n사냥감 " + (prey != null && prey.Health > 0 ? prey.monsterName : "없음");
        }
        return "";
    }

    public void EndTurn()
    {
        if (!CanEndTurn()) return;
        turns.RequestEndPlayerTurn();
    }

    public void HideResult()
    {
        if (hud != null) hud.ForceRefresh();
        resultPanel.SetActive(false);
    }

    public void ShowResult(BattleResult result)
    {
        resultTitle.text = "전투 승리";
        resultDescription.text = "방을 완료하고 지도로 돌아갑니다.\n전투 보상은 아직 연결되지 않았습니다.";
        resultButtonLabel.text = "지도로 돌아가기";
        if (result == BattleResult.Escape)
        {
            resultTitle.text = "전투 탈출";
            resultDescription.text = "보상 없이 전투를 종료하고 지도로 돌아갑니다.";
        }
        if (result == BattleResult.Defeat)
        {
            resultTitle.text = "패배";
            resultDescription.text = "새 모험을 시작하면 체력과 시작 덱이 초기화됩니다.";
            resultButtonLabel.text = "새 모험 시작";
        }
        if (turns.stage.RunCompleted)
        {
            resultTitle.text = result == BattleResult.Victory ? "제1막 완료" : "제1막 종료";
            resultDescription.text = result == BattleResult.Victory
                ? "마지막 전투를 완료했습니다. 새 모험을 시작할 수 있습니다."
                : "보상 없이 마지막 전투를 종료했습니다. 새 모험을 시작할 수 있습니다.";
            resultButtonLabel.text = "새 모험 시작";
        }
        if (hud != null) hud.CloseAllModals();
        resultPanel.transform.SetAsLastSibling();
        resultPanel.SetActive(true);
        if (hud != null) hud.EnsureCanvasSorting();
    }

    public void ConfirmResult()
    {
        turns.ConfirmResult();
    }

    void OnDisable()
    {
        if (turns != null && turns.IsBattleRunning) turns.CancelBattle();
    }
}
