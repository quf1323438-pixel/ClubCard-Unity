using UnityEngine;
using UnityEngine.EventSystems;
using TMPro;

// An icon-only replacement for the old intent banner. Gameplay remains in BattleMonster.
public class MonsterIntentView : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public BattleActorView actor;
    public UnityEngine.UI.Image icon, secondaryIcon;
    public TMP_Text amount, cancelled;
    // Atlas order: attack, multi-hit, heavy, defend, prepare, coordinated, support, summon.
    public Sprite[] icons;
    bool hovering;
    string tooltip;

    public void Refresh()
    {
        if (actor == null || actor.monster == null) return;
        MonsterIntent intent = actor.monster.NextIntent();
        bool unavailable = intent.kind == MonsterIntentKind.Unavailable;
        icon.sprite = Icon(unavailable ? MonsterIntentKind.Prepare : intent.kind);
        icon.color = unavailable ? new Color(.5f, .5f, .5f, .85f) : Color.white;
        bool second = intent.secondary.HasValue;
        secondaryIcon.gameObject.SetActive(second);
        if (second) secondaryIcon.sprite = Icon(intent.secondary.Value);
        icon.rectTransform.anchoredPosition = new Vector2(second ? -12 : 0, 10);
        amount.text = intent.value;
        amount.gameObject.SetActive(!string.IsNullOrEmpty(intent.value));
        cancelled.gameObject.SetActive(unavailable);
        string description = "<b>" + actor.monster.NextActionCaption() + "</b>\n" + actor.monster.NextActionText()
            + "\n브레이크 " + actor.monster.breakGauge.ToString("0.#") + " / 100";
        if (!string.IsNullOrEmpty(intent.value)) description += "\n<size=80%>예고 수치: 방어·피해 감소 적용 전</size>";
        if (tooltip != description)
        {
            tooltip = description;
            if (hovering) Show();
        }
    }

    Sprite Icon(MonsterIntentKind kind)
    {
        int index = (int)kind;
        return icons != null && index >= 0 && index < icons.Length ? icons[index] : null;
    }

    bool CanShow()
    {
        if (actor == null || actor.hud == null || actor.monster == null || actor.monster.health <= 0) return false;
        var group = GetComponentInParent<CanvasGroup>();
        return group == null || group.alpha > .01f;
    }

    void Show()
    {
        if (CanShow()) actor.hud.ShowStatusTooltip((RectTransform)transform, tooltip);
    }

    public void OnPointerEnter(PointerEventData data) { hovering = true; Refresh(); Show(); }
    public void OnPointerExit(PointerEventData data) { hovering = false; if (actor != null && actor.hud != null) actor.hud.HideTooltip(); }
    void OnDisable() { if (hovering && actor != null && actor.hud != null) actor.hud.HideTooltip(); hovering = false; }
    void Update() { if (hovering && !CanShow()) { if (actor != null && actor.hud != null) actor.hud.HideTooltip(); hovering = false; } }
}
