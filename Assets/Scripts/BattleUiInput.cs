using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

// 전투 HUD 키보드 입력만 담당한다(Input System 전용 프로젝트).
// - Space: 턴 종료. BattleUI.CanEndTurn(전투 진행·HandManager.CanUseCards·모달 없음·연출 잠금 아님)에 더해
//   카드 드래그 중, 마우스 버튼을 누르고 있는 중, 텍스트 입력 중, 결과 창 표시 중이면 무시한다.
// - Escape: 열린 HUD 모달을 하나 닫는다.
// 키를 누른 프레임에만 검사한다. 평소 프레임에는 Keyboard.current 읽기만 한다.
public class BattleUiInput : MonoBehaviour
{
    public BattleUI ui;
    public BattleHudView hud;
    // HandManager의 카드 부모(HandArea). 드래그 중인 카드를 Space를 누른 순간에만 찾는다.
    public RectTransform cardRoot;

    public bool LastSpaceAccepted { get; private set; }
    public string LastSpaceRejectReason { get; private set; } = "";

    void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null) return;
        if (keyboard.escapeKey.wasPressedThisFrame && hud != null && hud.IsModalOpen && !IsTyping())
            hud.CloseTopModal();
        if (keyboard.spaceKey.wasPressedThisFrame) TrySpaceEndTurn();
    }

    // 검증용으로도 호출할 수 있게 공개한다. 실제로 턴 종료를 요청했으면 true.
    public bool TrySpaceEndTurn()
    {
        string reason = SpaceBlockReason();
        LastSpaceRejectReason = reason;
        LastSpaceAccepted = reason == null;
        if (reason != null) return false;
        ui.EndTurn();
        return true;
    }

    public string SpaceBlockReason()
    {
        if (ui == null) return "BattleUI 없음";
        if (!isActiveAndEnabled) return "전투 화면 아님";
        if (hud != null && hud.IsModalOpen) return "모달 열림";
        if (ui.resultPanel != null && ui.resultPanel.activeInHierarchy) return "결과 창";
        if (IsTyping()) return "텍스트 입력 중";
        if (IsDraggingCard()) return "카드 드래그 중";
        Mouse mouse = Mouse.current;
        if (mouse != null && mouse.leftButton.isPressed) return "마우스 버튼 누름";
        if (!ui.CanEndTurn()) return "턴 종료 불가 상태";
        return null;
    }

    static bool IsTyping()
    {
        EventSystem events = EventSystem.current;
        GameObject selected = events != null ? events.currentSelectedGameObject : null;
        if (selected == null) return false;
        TMP_InputField tmp = selected.GetComponent<TMP_InputField>();
        if (tmp != null && tmp.isFocused) return true;
        UnityEngine.UI.InputField legacy = selected.GetComponent<UnityEngine.UI.InputField>();
        return legacy != null && legacy.isFocused;
    }

    bool IsDraggingCard()
    {
        if (cardRoot == null) return false;
        for (int i = 0; i < cardRoot.childCount; i++)
        {
            CardDrag drag = cardRoot.GetChild(i).GetComponent<CardDrag>();
            if (drag != null && drag.IsDragging) return true;
        }
        return false;
    }
}
