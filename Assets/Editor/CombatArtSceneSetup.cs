#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using TMPro;
using static MapSceneBuilder;

// 기존 전투 화면에 몬스터·플레이어 원화를 덧붙이는 편집기 도구.
// - 기존 전투 UI(패널·label·체력바·카드 영역)는 삭제·재생성하지 않는다. label/체력바는 위치만 옮긴다.
// - 새 원화 PNG 3장(Assets/Art/Monsters)만 Sprite로 임포트한다. 기존 자산의 meta는 바꾸지 않는다.
// - 이미 설치돼 있으면 중단한다(중복 설치 방지). 씬은 저장하지 않는다(대표가 저장). Undo 가능.
// [테스트 배치] 원화는 정적 1장이며 전투 자세·방향은 기획 미정이다.
public static class CombatArtSceneSetup
{
    public const string PairHandPath = "Assets/Art/Monsters/PairHand.png";     // Figma 344:38
    public const string SignHolderPath = "Assets/Art/Monsters/SignHolder.png"; // Figma 344:48
    public const string ClownPath = "Assets/Art/Monsters/Clown.png";           // Figma 344:28
    static readonly string[] MonsterPaths = { PairHandPath, SignHolderPath, ClownPath };

    // 직업 선택 화면과 같은 원화(FrontendSceneSetup 참조). 기존 자산이라 임포트 설정을 바꾸지 않는다.
    static readonly string[] PlayerPaths = {
        "Assets/Figma/ImageFills/82eba379168f2fcd30b4d2d3aa2401e9e05d1234.png", // 전사
        "Assets/Figma/ImageFills/e25d03960e7b8e2bc0b1b069186a96b8a349fc21.png", // 마법사
        "Assets/Figma/ImageFills/9adb86968069c991586b2f11f9e927d278c0ee6c.png", // 궁수
    };

    // 몬스터 원화 영역(슬롯 패널 안, 아래쪽 글자 위). 1920×1080 기준 테스트 배치.
    // 높이는 패널 위로 약간 나오되 왼쪽 위 BattleUI.status(최대 3줄, y≈318 이상)와 겹치지 않게 정했다.
    const float ArtWidth = 170f;
    const float ArtHeight = 145f;
    const float LabelHeight = 105f;

    [MenuItem("Tools/Combat/Add Combat Art")]
    public static void Build()
    {
        if (Application.isPlaying) throw new System.Exception("Stop Play first.");
        if (Object.FindObjectsByType<MonsterArtView>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length > 0 ||
            Object.FindObjectsByType<PlayerArtView>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length > 0)
            throw new System.Exception("전투 원화가 이미 설치돼 있습니다. 중복 설치하지 않습니다.");
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        if (stage == null || stage.turns == null || stage.turns.battle == null || stage.turns.hand == null || stage.battleView == null)
            throw new System.Exception("전투가 연결된 Test 씬을 먼저 여세요.");
        BattleContext battle = stage.turns.battle;
        List<BattleMonster> slots = new List<BattleMonster>();
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster enemy = battle.enemies[i] as BattleMonster;
            if (enemy == null || !(enemy.transform is RectTransform)) throw new System.Exception("적 슬롯 " + i + "이 BattleMonster(UI)가 아닙니다.");
            slots.Add(enemy);
        }
        if (slots.Count == 0) throw new System.Exception("적 슬롯이 없습니다.");

        ImportMonsterSprites();
        Sprite pairHand = LoadSprite(PairHandPath);
        Sprite signHolder = LoadSprite(SignHolderPath);
        Sprite clown = LoadSprite(ClownPath);
        Sprite[] jobs = new Sprite[3];
        for (int i = 0; i < 3; i++) jobs[i] = LoadSprite(PlayerPaths[i]);

        // ── 몬스터 슬롯: 원화 추가 + 기존 label/체력바 위치 조정 ──
        for (int i = 0; i < slots.Count; i++)
        {
            BattleMonster enemy = slots[i];
            RectTransform panel = (RectTransform)enemy.transform;
            float h = panel.sizeDelta.y;
            float w = panel.sizeDelta.x;

            if (enemy.healthBar != null && enemy.healthBar.transform.parent is RectTransform track && track.parent == panel)
            {
                Undo.RecordObject(track, "Add Combat Art");
                track.anchoredPosition = new Vector2(0, -h / 2 + 12);
            }
            if (enemy.label != null && enemy.label.transform.parent == panel)
            {
                RectTransform labelRect = enemy.label.rectTransform;
                Undo.RecordObject(labelRect, "Add Combat Art");
                Undo.RecordObject(enemy.label, "Add Combat Art");
                labelRect.anchoredPosition = new Vector2(0, -h / 2 + 26 + LabelHeight / 2);
                labelRect.sizeDelta = new Vector2(w - 20, LabelHeight);
                // 글자 내용은 그대로. 좁아진 영역에서 넘치지 않도록 원래 크기 이하로만 자동 축소한다.
                enemy.label.fontSizeMax = enemy.label.fontSize;
                enemy.label.fontSizeMin = 12;
                enemy.label.enableAutoSizing = true;
            }

            var art = Image("MonsterArt", panel, 0, 0, ArtWidth, ArtHeight, Color.white);
            art.rectTransform.pivot = new Vector2(0.5f, 0f); // 하단 중앙 기준
            art.rectTransform.anchoredPosition = new Vector2(0, -h / 2 + 28 + LabelHeight);
            art.preserveAspect = true;
            art.raycastTarget = false; // 클릭은 기존 패널(대상 선택)이 받는다
            art.transform.SetAsFirstSibling(); // 글자·체력바보다 뒤
            art.enabled = false; // 실행 시 kind에 맞춰 켠다(연습 몬스터는 원화 없음)
            var view = art.gameObject.AddComponent<MonsterArtView>();
            view.monster = enemy;
            view.image = art;
            view.pairHand = pairHand;
            view.signHolder = signHolder;
            view.clown = clown;
            Undo.RegisterCreatedObjectUndo(art.gameObject, "Add Combat Art");
        }

        // ── 플레이어: 전투 화면 왼쪽, 배경 바로 위(카드·결과창보다 뒤) ──
        Transform battleView = stage.battleView.transform;
        var player = Image("PlayerArt", battleView, -780, 100, 300, 260, Color.white);
        player.preserveAspect = true;
        player.raycastTarget = false; // 카드 드롭을 막지 않는다
        Transform background = battleView.Find("Background");
        player.transform.SetSiblingIndex(background != null ? background.GetSiblingIndex() + 1 : 0);
        player.enabled = false;
        var playerView = player.gameObject.AddComponent<PlayerArtView>();
        playerView.hand = stage.turns.hand;
        playerView.image = player;
        playerView.warrior = jobs[0];
        playerView.mage = jobs[1];
        playerView.archer = jobs[2];
        Undo.RegisterCreatedObjectUndo(player.gameObject, "Add Combat Art");

        var note = Text("CombatArtTestNote", battleView, "원화: 정적 테스트 표시 (전투 자세·방향 미정)", 640, 505, 600, 30, 18);
        note.alignment = TextAlignmentOptions.MidlineRight;
        note.color = new Color(1f, 1f, 1f, 0.55f);
        Undo.RegisterCreatedObjectUndo(note.gameObject, "Add Combat Art");

        EditorSceneManager.MarkSceneDirty(stage.gameObject.scene);
        Debug.Log("전투 원화를 추가했습니다(슬롯 " + slots.Count + "개 + 플레이어). 씬은 저장하지 않았습니다. Tools/Combat/Check Combat Art로 확인하세요.");
    }

    // 새 PNG만 Sprite(Single, PPU100, 하단 중앙 pivot, 알파 투명, 밉맵 없음)로 맞춘다. 이미 맞으면 meta를 다시 쓰지 않는다.
    static void ImportMonsterSprites()
    {
        foreach (string path in MonsterPaths)
        {
            AssetDatabase.ImportAsset(path); // meta가 아직 없을 때 생성
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null) throw new System.Exception("원화를 찾지 못했습니다: " + path);
            if (IsImportedAsSprite(importer)) continue;
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = 100;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.maxTextureSize = 2048;
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.spriteAlignment = (int)SpriteAlignment.BottomCenter;
            settings.spritePivot = new Vector2(0.5f, 0f);
            importer.SetTextureSettings(settings);
            importer.SaveAndReimport();
        }
    }

    static bool IsImportedAsSprite(TextureImporter importer)
    {
        var settings = new TextureImporterSettings();
        importer.ReadTextureSettings(settings);
        return importer.textureType == TextureImporterType.Sprite &&
               importer.spriteImportMode == SpriteImportMode.Single &&
               Mathf.Approximately(importer.spritePixelsPerUnit, 100) &&
               importer.alphaIsTransparency && !importer.mipmapEnabled &&
               settings.spriteAlignment == (int)SpriteAlignment.BottomCenter;
    }

    static Sprite LoadSprite(string path)
    {
        Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
        if (sprite == null) throw new System.Exception("Sprite로 불러오지 못했습니다: " + path);
        return sprite;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new System.Exception("Combat art check failed: " + message);
    }

    // Build 뒤 편집 상태 또는 Play 중에 실행한다. 데이터를 바꾸지 않는다.
    [MenuItem("Tools/Combat/Check Combat Art")]
    public static void CheckSetup()
    {
        foreach (string path in MonsterPaths)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Check(importer != null && IsImportedAsSprite(importer), "임포트 설정 " + path);
        }
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        Check(stage != null && stage.turns != null && stage.turns.battle != null && stage.turns.hand != null, "전투 연결");
        var views = Object.FindObjectsByType<MonsterArtView>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int slots = 0;
        foreach (CardTarget target in stage.turns.battle.enemies)
        {
            BattleMonster enemy = target as BattleMonster;
            if (enemy == null) continue;
            slots++;
            int found = 0;
            foreach (MonsterArtView view in views)
            {
                if (view.monster != enemy) continue;
                found++;
                Check(view.transform.parent == enemy.transform, enemy.name + " 원화가 슬롯 안에 있음");
                Check(view.image != null && !view.image.raycastTarget, enemy.name + " 원화 Image(클릭 통과)");
                Check(view.pairHand != null && view.signHolder != null && view.clown != null, enemy.name + " 원화 3종 연결");
                Check(view.SpriteFor(MonsterKind.Practice) == view.practice, enemy.name + " 연습 몬스터 처리");
            }
            Check(found == 1, enemy.name + " 원화는 1개여야 함 (현재 " + found + ")");
            Check(enemy.label != null && enemy.healthBar != null, enemy.name + " 기존 label/체력바 유지");
        }
        Check(views.Length == slots, "원화 수 = 슬롯 수");
        var players = Object.FindObjectsByType<PlayerArtView>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        Check(players.Length == 1, "PlayerArtView는 1개여야 함 (현재 " + players.Length + ")");
        Check(players[0].hand == stage.turns.hand, "PlayerArtView → HandManager");
        Check(players[0].transform.parent == stage.battleView.transform, "플레이어 원화는 BattleView 안");
        Check(players[0].warrior != null && players[0].mage != null && players[0].archer != null, "직업 원화 3종 연결");
        Check(players[0].image != null && !players[0].image.raycastTarget, "플레이어 원화 클릭 통과");
        Debug.Log("PASS: 전투 원화 — 슬롯 " + slots + "개에 몬스터 원화 1개씩, 플레이어 원화 1개, 새 PNG 3장 임포트 설정.");
    }
}
#endif
