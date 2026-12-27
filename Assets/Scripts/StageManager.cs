using UnityEngine;

public class StageManager : MonoBehaviour
{
    public MapNode map;
    public TurnManager turns;
    public GameObject mapView;
    public GameObject battleView;
    public RunData run;
    public CardServiceUI services;
    public RoomNode CurrentRoom { get; private set; }
    public bool RunCompleted { get; private set; }

    public void ResetStage()
    {
        CurrentRoom = null;
        RunCompleted = false;
    }

    // 지도→전투/보스/상점/조우: 커튼이 완전히 닫힌 뒤 기존 입장 처리(EnterRoomNow)를 1회 실행한다.
    // (PM 적용 결정 2026-12-07: 상점/조우도 mapView를 끄는 전체 화면이라 커튼 포함. 구매/판매 확인 창은 제외.)
    // 화면을 바꾸지 않는 미지원 방(연결 누락)은 기존처럼 즉시 처리한다.
    public void EnterRoom(RoomNode room)
    {
        if (!CanEnterRoom(room) || CurtainTransition.IsBusyAny) return;
        if (!IsBattleRoom(room) && !IsServiceRoom(room)) { EnterRoomNow(room); return; }
        // 닫히는 동안 다른 방이 눌려도 IsBusyAny로 거절. 닫힌 뒤 다시 검사해 무효면 교체하지 않는다.
        CurtainTransition.Request(this, () => { if (CanEnterRoom(room)) EnterRoomNow(room); }, null,
            IsBattleRoom(room) ? "지도→전투" : "지도→" + room.type);
    }

    bool IsServiceRoom(RoomNode room)
    {
        return services != null && (room.type == RoomType.Shop || room.type == RoomType.Encounter);
    }

    bool CanEnterRoom(RoomNode room)
    {
        return room != null && CurrentRoom == null && !RunCompleted && map.CanSelectRoom(room);
    }

    bool IsBattleRoom(RoomNode room)
    {
        return turns != null && (room.type == RoomType.Battle || room.type == RoomType.Boss);
    }

    // 기존 방 입장 Core. 직접 부르지 말고 EnterRoom을 쓴다(커튼 없는 환경에서는 같은 동작).
    void EnterRoomNow(RoomNode room)
    {
        if (!CanEnterRoom(room)) return;
        CurrentRoom = room;
        map.currentRoom = room;
        map.RefreshNodes();
        if (IsBattleRoom(room))
        {
            mapView.SetActive(false);
            battleView.SetActive(true);
            // 보스 판정이 필요한 카드가 있으므로 전투 준비 전에 설정한다.
            for (int i = 0; i < turns.battle.enemies.Count; i++)
            {
                BattleMonster enemy = turns.battle.enemies[i] as BattleMonster;
                if (enemy != null) enemy.boss = room.type == RoomType.Boss;
            }
            turns.StartBattle();
        }
        else if (IsServiceRoom(room))
        {
            mapView.SetActive(false);
            services.Open(room);
        }
        Debug.Log("방 입장: " + room.type + " / " + (room.floor + 1) + "층");
    }

    // 상점/조우→지도: 커튼 뒤에서 기존 복귀 처리(ReturnFromServiceNow)를 1회. 전환 중 중복 '떠나기'는 거절.
    public void ReturnFromService()
    {
        if (!CanReturnFromService() || CurtainTransition.IsBusyAny) return;
        CurtainTransition.Request(this, () => { if (CanReturnFromService()) ReturnFromServiceNow(); }, null, "서비스→지도");
    }

    bool CanReturnFromService()
    {
        if (services == null || CurrentRoom == null) return false;
        return CurrentRoom.type == RoomType.Shop || CurrentRoom.type == RoomType.Encounter;
    }

    void ReturnFromServiceNow()
    {
        services.Close();
        mapView.SetActive(true);
        CompleteRoom();
    }

    // 전투→지도: 결과 확인 후 커튼 뒤에서 기존 복귀 처리를 1회. 결과(승리/보스 완료)는 EndBattle에서 이미 확정됐다.
    // 반환 false = 다른 전환 중이라 거절(아무것도 바뀌지 않음, 결과 창 유지).
    public bool ReturnFromBattle()
    {
        return CurtainTransition.Request(this, ReturnFromBattleNow, null, "전투→지도");
    }

    void ReturnFromBattleNow()
    {
        battleView.SetActive(false);
        mapView.SetActive(true);
        CompleteRoom();
    }

    // 새 모험: 직업 검사는 즉시(잘못된 값이면 커튼도 열지 않는다), 초기화는 커튼 뒤에서 1회.
    // 이미 닫힌 커튼의 swap 안(직업 확정·패배 결과 등)에서 부르면 같은 가림 구간에서 바로 실행된다.
    public bool StartNewRun(CharacterClass job)
    {
        // 직업을 먼저 검사한다. 잘못된 값이면 진행 중인 모험을 건드리지 않는다.
        if (!IsPlayableJob(job))
        {
            Debug.LogError("새 모험 직업이 올바르지 않습니다: " + job);
            return false;
        }
        return CurtainTransition.Request(this, () => StartNewRunNow(job), null, "새 모험");
    }

    void StartNewRunNow(CharacterClass job)
    {
        turns.CancelBattle();
        if (run != null) run.ResetRun();
        if (services != null) services.Close();
        // 직업(덱)을 먼저 정한 뒤 체력을 초기화한다. 직업별 체력은 hand.SelectedJob을 기준으로 적용할 수 있다.
        turns.hand.PrepareDeck(job);
        turns.battle.ResetPlayer();
        ResetStage();
        battleView.SetActive(false);
        mapView.SetActive(true);
        map.GenerateMap();
    }

    public static bool IsPlayableJob(CharacterClass job)
    {
        return job == CharacterClass.Warrior || job == CharacterClass.Mage || job == CharacterClass.Archer;
    }

    public void CompleteRoom()
    {
        if (CurrentRoom == null) return;
        CurrentRoom.visited = true;
        if (CurrentRoom.type == RoomType.Boss) RunCompleted = true;
        CurrentRoom = null;
        map.RefreshNodes();
    }
}

// 기존 세 종류의 번호는 유지하고 보스만 뒤에 추가한다.
public enum RoomType { Battle, Shop, Encounter, Boss }
