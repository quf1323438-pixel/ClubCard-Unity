using UnityEngine;

// 전투 화면의 플레이어 원화 표시만 담당한다. HandManager.SelectedJob을 읽기만 한다.
// 이름·체력·방어 표찰은 BattleActorView(플레이어), 마나 등은 HUD가 표시한다.
// [테스트 표시] 직업 선택 화면과 같은 원화 3장을 쓴다. 전투 자세·방향은 기획 미정.
public class PlayerArtView : MonoBehaviour
{
    public HandManager hand;
    public UnityEngine.UI.Image image;

    [Header("직업별 원화 (직업 선택 화면과 같은 파일)")]
    public Sprite warrior;
    public Sprite mage;
    public Sprite archer;

    CharacterClass shownJob = CharacterClass.None;

    void Update()
    {
        if (hand == null || image == null) return;
        CharacterClass job = hand.SelectedJob;
        if (job == shownJob) return;
        shownJob = job;
        Sprite sprite = SpriteFor(job);
        image.sprite = sprite;
        image.enabled = sprite != null;
    }

    public Sprite SpriteFor(CharacterClass job)
    {
        switch (job)
        {
            case CharacterClass.Warrior: return warrior;
            case CharacterClass.Mage: return mage;
            case CharacterClass.Archer: return archer;
        }
        return null;
    }
}
