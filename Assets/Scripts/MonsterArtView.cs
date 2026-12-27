using UnityEngine;

// 몬스터 슬롯 하나의 원화 표시만 담당한다. BattleMonster.kind를 읽기만 하고 전투 값은 바꾸지 않는다.
// 체력·상태·다음 행동 표찰은 BattleActorView가 표시한다(BattleStageSetup 적용 후 기존 label은 숨김).
// [테스트 표시] 원화는 정적 1장이다. 전투 자세·바라보는 방향·행동 프레임은 기획 미정.
public class MonsterArtView : MonoBehaviour
{
    public BattleMonster monster;
    public UnityEngine.UI.Image image;

    [Header("종류별 원화 (Assets/Art/Monsters, Sources.json 참조)")]
    public Sprite pairHand;
    public Sprite signHolder;
    public Sprite clown;
    // 기존 연습 몬스터에는 원화가 없다. 비워 두면 그림을 숨기고 기존 패널만 보인다.
    public Sprite practice;

    [Header("테스트 표시")]
    public Color aliveColor = Color.white;
    public Color defeatedColor = new Color(1f, 1f, 1f, 0.35f);

    MonsterKind shownKind;
    bool shown;

    void Update()
    {
        if (monster == null || image == null) return;
        if (!shown || shownKind != monster.kind)
        {
            shown = true;
            shownKind = monster.kind;
            Sprite sprite = SpriteFor(monster.kind);
            image.sprite = sprite;
            image.enabled = sprite != null;
        }
        image.color = monster.Health > 0 ? aliveColor : defeatedColor;
    }

    public Sprite SpriteFor(MonsterKind kind)
    {
        switch (kind)
        {
            case MonsterKind.PairHand: return pairHand;
            case MonsterKind.SignHolder: return signHolder;
            case MonsterKind.Clown: return clown;
        }
        return practice;
    }
}
