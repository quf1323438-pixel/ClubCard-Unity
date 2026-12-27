using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.Splines;

public class HandManager : MonoBehaviour
{
    public TurnManager turnManager;
    [SerializeField]
    private CardDatabase cardDatabase;

    [SerializeField]
    private CardEffectResolver effects;

    // 직업 선택창이 연결되기 전에는 이 값으로 테스트한다.
    [SerializeField]
    private CharacterClass selectedJob = CharacterClass.Warrior;

    [SerializeField]
    private GameObject cardPrefab;

    [SerializeField]
    private RectTransform handArea;

    [SerializeField]
    private RectTransform drawPoint;

    [SerializeField]
    private SplineContainer splineContainer;

    [SerializeField]
    private float cardSpacing = 0.1f;

    // [확정] 전투 스테이지 첫 턴 5장, 이후 턴(다음 웨이브 포함) 3장. 기존 cardsPerTurn 값을 이어받는다.
    [SerializeField]
    [Min(0)]
    [FormerlySerializedAs("cardsPerTurn")]
    private int firstTurnDraw = 5;

    [SerializeField]
    [Min(0)]
    private int laterTurnDraw = 3;

    // [확정] 손패 최대 10장. 넘치는 카드는 소멸 더미로 간다.
    [SerializeField]
    [Min(1)]
    private int handLimit = 10;

    [SerializeField]
    [Min(0f)]
    private float drawInterval = 0.15f;

    public CharacterClass SelectedJob { get { return selectedJob; } }

    public BattleTurn CurrentTurn { get; private set; } = BattleTurn.Monster;
    public bool IsDrawing { get; private set; }

    private Coroutine drawRoutine;
    private bool firstTurnOfStage = true;
    public int HandLimit { get { return handLimit; } }

    // 현재 화면에 나와 있는 카드들을 저장한다.
    private List<GameObject> handCards = new List<GameObject>();

    private void Start()
    {
        if (cardDatabase.CurrentDeck == null)
        {
            PrepareDeck(selectedJob);
        }
    }

    // 직업 선택 담당자가 선택한 열거형 값을 이 메서드에 전달한다.
    public void PrepareDeck(CharacterClass job)
    {
        cardDatabase.CreateStartingDeck(job);
        selectedJob = job;
        firstTurnOfStage = true;
        // StageManager가 ResetPlayer 뒤 PrepareDeck을 부르는 기존 순서에서도 직업별 최대 체력을 맞춘다.
        BattleContext battle = turnManager != null ? turnManager.battle : null;
        if (battle == null && effects != null) battle = effects.context as BattleContext;
        if (battle != null) battle.ApplyJob(job);

        StopDrawing();
        CurrentTurn = BattleTurn.Monster;
        ClearHandObjects();
        if (effects != null) { effects.stageProps.ResetRun(); effects.ResetStage(); }

        Debug.Log(job + " 시작 덱 준비: " + cardDatabase.CurrentDeck.drawPile.Count + "장");
    }

    // 지도 담당자가 다음 전투를 시작할 때 호출. 새 덱을 만들지 않는다.
    public void BeginStage()
    {
        if (cardDatabase.CurrentDeck == null) { PrepareDeck(selectedJob); return; }
        StopDrawing();
        CurrentTurn = BattleTurn.Monster;
        firstTurnOfStage = true;
        ClearHandObjects();
        cardDatabase.CurrentDeck.ResetForStage();
        if (effects != null) effects.ResetStage();
    }

    // 전투 종료는 턴 종료와 다르다. 종료 효과를 다시 실행하지 않고 정리만 한다.
    public void FinishBattle()
    {
        StopDrawing();
        CurrentTurn = BattleTurn.Monster;
        ClearHandObjects();
        if (cardDatabase.CurrentDeck != null) cardDatabase.CurrentDeck.ResetForStage();
    }

    private void ClearHandObjects()
    {
        for (int i = 0; i < handCards.Count; i++)
        {
            handCards[i].SetActive(false);
            Destroy(handCards[i]);
        }

        handCards.Clear();
    }

    // 팀원의 턴 시스템에서 플레이어 턴 또는 몬스터 턴을 알려준다.
    public bool ChangeTurn(BattleTurn turn)
    {
        if (!isActiveAndEnabled || CurrentTurn == turn)
        {
            return false;
        }

        if (cardDatabase.CurrentDeck == null)
        {
            PrepareDeck(selectedJob);
        }

        StopDrawing();
        CurrentTurn = turn;

        if (turn == BattleTurn.Player)
        {
            if (effects != null) effects.BeginPlayerTurn();
            IsDrawing = true;
            drawRoutine = StartCoroutine(DrawCards());

            // 뽑을 카드가 없어 코루틴이 바로 끝난 경우도 정리한다.
            if (!IsDrawing)
            {
                drawRoutine = null;
            }
        }
        else
        {
            if (effects != null) effects.EndPlayerTurn();
            DiscardTurnHand();
        }

        Debug.Log("턴 변경: " + turn);
        return true;
    }

    // 플레이어 입력 게이트 = UI 입력 잠금(모달·연출) + 규칙 게이트. 드래그·UseCard 입구·턴 종료 버튼/Space가 쓴다.
    public bool CanUseCards()
    {
        // HUD 모달·연출 잠금은 입력만 막고 턴/드로우/전투 데이터는 유지한다.
        if (InputBlocked) return false;
        // 커튼 전환 중에는 입력만 막는다. 규칙 게이트·예약 확정·턴 종료 요청은 막지 않는다.
        if (CurtainTransition.IsBusyAny) return false;
        // 연출(Combat3D) 자체 게이트: HUD가 없거나 꺼져도 예약·클로즈업 중 입력을 막는다.
        if (CardUseHeld != null && CardUseHeld()) return false;
        return RulesAllowCardUse();
    }

    // 규칙 게이트(F1 분리): 입력 잠금과 무관하게 지금이 카드 사용/턴 종료가 규칙상 가능한 플레이어 턴인지.
    // TurnManager.RequestEndPlayerTurn은 이것만 본다 → 연출 잠금 중 카드가 요청한 턴 종료가 버려지지 않는다.
    public bool RulesAllowCardUse()
    {
        if (turnManager != null && !turnManager.IsBattleRunning) return false;
        if (effects != null && (effects.StageEnded || effects.context.Health <= 0)) return false;
        return isActiveAndEnabled && CurrentTurn == BattleTurn.Player && !IsDrawing;
    }

    public int RemainingHandCount { get { return cardDatabase.CurrentDeck != null ? cardDatabase.CurrentDeck.handCards.Count : 0; } }

    public bool InputBlocked { get; private set; }

    // 연출 Busy 입력 게이트(Combat3D Director가 설정). 규칙 게이트 RulesAllowCardUse에는 쓰지 않는다.
    public System.Func<bool> CardUseHeld;

    public void SetInputBlocked(bool blocked)
    {
        InputBlocked = blocked;
    }

    private IEnumerator DrawCards()
    {
        WaitForSeconds delay = new WaitForSeconds(drawInterval);

        int count = CombatRules.DrawCount(firstTurnOfStage, firstTurnDraw, laterTurnDraw);
        firstTurnOfStage = false;
        if (effects != null) count += effects.ConsumeExtraDraw();

        for (int i = 0; i < count; i++)
        {
            if (DrawOneCard() == null)
            {
                break;
            }

            yield return delay;
        }

        IsDrawing = false;
        drawRoutine = null;
    }

    private void StopDrawing()
    {
        if (drawRoutine != null)
        {
            StopCoroutine(drawRoutine);
            drawRoutine = null;
        }

        IsDrawing = false;
    }

    private void OnDisable()
    {
        StopDrawing();
    }

    public void DrawCard()
    {
        if (!CanUseCards())
        {
            return;
        }

        DrawOneCard();
    }

    private CardDefinition DrawOneCard()
    {
        Deck deck = cardDatabase.CurrentDeck;
        CardDefinition drawnCard = deck.DrawOne();

        if (drawnCard == null)
        {
            Debug.Log("뽑을 카드가 없습니다.");
            return null;
        }

        // 손패가 가득 찬 상태에서 뽑은 카드는 소멸한다. (뽑기는 성공으로 본다)
        if (deck.handCards.Count > handLimit)
        {
            deck.handCards.Remove(drawnCard);
            deck.exhaustPile.Add(drawnCard);
            Debug.Log("손패 " + handLimit + "장 초과로 소멸: " + drawnCard.cardName);
            return drawnCard;
        }

        ShowCard(drawnCard);
        Debug.Log("드로우: " + drawnCard.cardName + " / ID: " + drawnCard.cardId);
        return drawnCard;
    }

    private void ShowCard(CardDefinition drawnCard)
    {
        GameObject card = Instantiate(cardPrefab, handArea);
        card.GetComponent<CardView>().SetCard(drawnCard);
        card.GetComponent<CardDrag>().Initialize(this);

        // 새 카드는 뽑기 위치에서 출발한다.
        card.transform.position = drawPoint.position;
        card.transform.localRotation = Quaternion.identity;

        handCards.Add(card);
        GameAudio.CardDraw();

        ArrangeCards();
    }

    public bool UseCard(CardView view, CardTarget target = null)
    {
        if (!CanUseCards())
        {
            return false;
        }

        if (view == null || !handCards.Contains(view.gameObject))
        {
            return false;
        }

        CardDefinition card = view.card;

        if (effects != null)
        {
            string reason;
            if (!effects.CanUse(card, target, out reason))
            {
                Debug.Log("카드 사용 불가: " + reason);
                return false;
            }
        }

        if (!cardDatabase.CurrentDeck.handCards.Contains(card)) return false;

        GameAudio.CardCast();
        // 3D 연출 예약: 검증만 끝내고 비용·효과·카드 이동은 하지 않는다.
        // 연출이 타격 시점에 CommitReservedCard로 정확히 1회 확정한다(그 전까지 HP/마나/더미 불변).
        if (ReserveCardUse != null && ReserveCardUse(view, card, target)) return true;

        return UseCardCore(view, card, target);
    }

    // 연출(Combat3D)이 예약한 카드를 타격 시점에 확정한다. UI 입력 잠금(연출 잠금)은 무시하지만
    // 규칙 게이트·카드가 아직 손패에 있는지·사용 가능 여부(마나/대상)는 다시 확인한다. 실패하면 아무것도 바꾸지 않는다.
    public bool CommitReservedCard(CardView view, CardDefinition card, CardTarget target)
    {
        if (view == null || view.card != card || !RulesAllowCardUse()) return false;
        if (!handCards.Contains(view.gameObject) || !cardDatabase.CurrentDeck.handCards.Contains(card)) return false;
        if (effects != null)
        {
            string reason;
            if (!effects.CanUse(card, target, out reason))
            {
                Debug.Log("예약 카드 확정 불가: " + reason);
                return false;
            }
        }
        return UseCardCore(view, card, target);
    }

    // 예약 중 숨겼던 카드 표시를 되돌린다(취소·타임아웃·전투 종료로 미확정일 때). 카드/비용은 그대로다.
    public void RestoreReservedCard(CardView view)
    {
        if (view == null) return;
        SetCardVisible(view, true);
        if (handCards.Contains(view.gameObject)) ArrangeCards();
    }

    // 예약 중 카드 숨김. 드래그 종료 처리가 정상으로 돌도록 비활성 대신 CanvasGroup alpha만 바꾼다.
    public void SetCardVisible(CardView view, bool visible)
    {
        if (view == null) return;
        CanvasGroup group = view.GetComponent<CanvasGroup>();
        if (group == null) group = view.gameObject.AddComponent<CanvasGroup>();
        group.alpha = visible ? 1f : 0f;
    }

    // 기존 카드 사용 본체. 비용·효과·카드 이동·턴 종료 요청을 한 번에 처리한다.
    private bool UseCardCore(CardView view, CardDefinition card, CardTarget target)
    {
        // 사용 중인 카드는 손패에서 먼저 빼고, 효과가 끝난 뒤 버린다.
        // 그래야 '손패 전체 불태우기'가 자기 자신을 다시 시전하지 않는다.
        Deck deck = cardDatabase.CurrentDeck;
        if (!deck.handCards.Contains(card)) return false;
        // 연출 스냅샷(읽기 전용). 규칙 확정 전 HP/방어를 기록만 한다.
        if (CardUsing != null) CardUsing(card, target);
        deck.handCards.Remove(card);
        RemoveHandObject(view.gameObject);
        if (effects != null) effects.Use(card, target);
        // 패시브 지급 카드(궁수 조준)는 사용 후 소멸해 덱에 쌓이지 않는다.
        if (card.passiveGranted || card.exhaustOnPlay) deck.exhaustPile.Add(card);
        else deck.discardPile.Add(card);
        // 효과와 카드 이동이 모두 끝나야 턴 종료를 요청한다.
        if (effects != null && effects.ConsumeEndTurnRequest())
        {
            if (turnManager != null) turnManager.RequestEndPlayerTurn();
            else ChangeTurn(BattleTurn.Monster); // 이전 단독 카드 테스트용
        }
        Debug.Log("카드 사용 / ID: " + card.cardId + " / 이름: " + card.cardName + " / 효과: " + card.description);
        if (CardUsed != null) CardUsed(card, target);
        return true;
    }

    // 연출 예약 입구. true를 돌려주면 연출이 이 카드를 맡아 타격 시점에 CommitReservedCard를 부른다.
    public System.Func<CardView, CardDefinition, CardTarget, bool> ReserveCardUse;

    // 연출 연결(Combat3D). 구독자는 규칙 값을 바꾸지 않는다.
    public event System.Action<CardDefinition, CardTarget> CardUsing;
    public event System.Action<CardDefinition, CardTarget> CardUsed;

    // 테스트 API용: 손패에서 조건에 맞는 첫 카드 표시 객체.
    public CardView FindHandCard(System.Predicate<CardDefinition> match)
    {
        for (int i = 0; i < handCards.Count; i++)
        {
            CardView v = handCards[i] != null ? handCards[i].GetComponent<CardView>() : null;
            if (v != null && v.card != null && match(v.card)) return v;
        }
        return null;
    }

    public CardDefinition DrawEffectCard()
    {
        if (CurrentTurn == BattleTurn.Player) return DrawOneCard();
        return null;
    }

    public void GiveCard(CardDefinition definition)
    {
        CardDefinition copy = definition.CreateCopy();
        copy.temporary = true;
        ReturnCard(copy);
    }

    // 상점/보상으로 영구 획득할 때 사용. 테스트/효과 생성 카드와 구분한다.
    // [확정] 다른 직업 카드는 영구 획득할 수 없다. 획득하면 true.
    public bool AcquireCard(CardDefinition definition)
    {
        if (!CanOwnCard(definition))
        {
            Debug.Log("다른 직업 카드는 획득할 수 없습니다: " + (definition != null ? definition.cardName : "없음"));
            return false;
        }
        CardDefinition copy = definition.CreateCopy();
        copy.temporary = false;
        cardDatabase.CurrentDeck.drawPile.Add(copy);
        return true;
    }

    // 상점 등이 골드를 쓰기 전에 확인할 수 있도록 공개한다.
    public bool CanOwnCard(CardDefinition definition)
    {
        return CardEffectResolver.CanJobUse(definition, selectedJob);
    }

    // 제물처럼 이미 존재하는 한 장을 돌려줄 때는 복제하지 않는다.
    // [임시] 생성·복귀 카드도 손패가 가득 차 있으면 소멸한다.
    public void ReturnCard(CardDefinition card)
    {
        Deck deck = cardDatabase.CurrentDeck;
        if (CombatRules.HandIsFull(deck.handCards.Count, handLimit))
        {
            deck.exhaustPile.Add(card);
            Debug.Log("손패 " + handLimit + "장 초과로 소멸: " + card.cardName);
            return;
        }
        deck.handCards.Add(card);
        ShowCard(card);
    }

    private void RemoveHandObject(GameObject card)
    {
        handCards.Remove(card);
        card.SetActive(false);
        Destroy(card);
        ArrangeCards();
    }

    private void DiscardTurnHand()
    {
        for (int i = handCards.Count - 1; i >= 0; i--)
        {
            GameObject cardObject = handCards[i];
            CardDefinition card = cardObject.GetComponent<CardView>().card;
            // 데우스 엑스 마키나의 '턴이 끝나도 유지' 효과만 예외다.
            if (card.cardId == "111") continue;
            if (card.passiveGranted)
            {
                cardDatabase.CurrentDeck.handCards.Remove(card);
                cardDatabase.CurrentDeck.exhaustPile.Add(card);
            }
            else cardDatabase.CurrentDeck.DiscardCard(card);
            RemoveHandObject(cardObject);
        }
    }

    public int AvailableCardCount()
    {
        Deck deck = cardDatabase.CurrentDeck;
        return deck.drawPile.Count + deck.handCards.Count + deck.discardPile.Count;
    }

    public int ExhaustHand(string id)
    {
        int count = 0;
        for (int i = handCards.Count - 1; i >= 0; i--)
        {
            GameObject cardObject = handCards[i];
            CardDefinition card = cardObject.GetComponent<CardView>().card;
            if (card.cardId != id) continue;
            cardDatabase.CurrentDeck.handCards.Remove(card);
            cardDatabase.CurrentDeck.exhaustPile.Add(card);
            RemoveHandObject(cardObject);
            count++;
        }
        return count;
    }

    public CardDefinition[] ExhaustAllHand()
    {
        Deck deck = cardDatabase.CurrentDeck;
        CardDefinition[] cards = deck.handCards.ToArray();
        deck.exhaustPile.AddRange(deck.handCards);
        deck.handCards.Clear();
        ClearHandObjects();
        return cards;
    }

    public void ExhaustDeckCards(int count)
    {
        Deck deck = cardDatabase.CurrentDeck;
        // 뽑기 더미 → 버린 더미 → 손패 순서로 태운다.
        for (int i = 0; i < count; i++)
        {
            List<CardDefinition> pile = deck.drawPile;
            if (pile.Count == 0) pile = deck.discardPile;
            if (pile.Count > 0)
            {
                int index = Random.Range(0, pile.Count);
                deck.exhaustPile.Add(pile[index]);
                pile.RemoveAt(index);
            }
            else if (handCards.Count > 0)
            {
                GameObject cardObject = handCards[handCards.Count - 1];
                CardDefinition card = cardObject.GetComponent<CardView>().card;
                deck.handCards.Remove(card);
                deck.exhaustPile.Add(card);
                RemoveHandObject(cardObject);
            }
        }
    }

    private void ArrangeCards()
    {
        float spacing = cardSpacing;

        // 스플라인은 시작이 0, 끝이 1이다. 카드가 많으면 간격을 줄인다.
        if (handCards.Count > 1)
        {
            float availableSpacing = 1f / (handCards.Count - 1);
            spacing = Mathf.Min(cardSpacing, availableSpacing);
        }

        // 카드들이 곡선 중앙인 0.5를 기준으로 좌우에 놓이도록 한다.
        float firstPosition = 0.5f - (handCards.Count - 1) * spacing / 2f;

        for (int i = 0; i < handCards.Count; i++)
        {
            float splinePosition = firstPosition + i * spacing;

            // 곡선의 위치와 진행 방향을 읽는다.
            Vector3 position = splineContainer.EvaluatePosition(splinePosition);
            Vector3 direction = splineContainer.EvaluateTangent(splinePosition);

            // 곡선의 월드 좌표를 카드 부모 기준의 좌표로 바꾼다.
            position = handArea.InverseTransformPoint(position);
            direction = handArea.InverseTransformDirection(direction);

            // 곡선이 향하는 방향에 맞춰 카드도 기울인다.
            float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;

            CardMovement movement = handCards[i].GetComponent<CardMovement>();
            movement.MoveTo(position, angle);
        }
    }
}
