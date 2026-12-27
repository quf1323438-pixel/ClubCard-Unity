#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using TMPro;

public static class MonsterIntentStyle
{
    const string Folder = "Assets/Art/BattleUI/Intent/";
    static readonly string[] Names = { "Attack", "MultiHit", "HeavyAttack", "Defend", "Prepare", "CoordinatedAttack", "Support", "Summon" };

    public static void Apply(BattleActorView actor)
    {
        if (actor == null || actor.monster == null || actor.intentPlate == null) return;
        var plate = actor.intentPlate;
        Undo.RegisterFullObjectHierarchyUndo(plate.gameObject, "Replace intent banner with icons");
        Undo.RecordObject(actor, "Replace intent banner with icons");
        Set(plate, 0, 0, 104, 100);
        actor.headOffset = new Vector2(0, 12);
        var frame = plate.GetComponent<UnityEngine.UI.Image>();
        if (frame != null) { frame.color = Color.clear; frame.raycastTarget = true; }
        if (actor.intentBack != null) actor.intentBack.gameObject.SetActive(false);
        if (actor.intentName != null) actor.intentName.gameObject.SetActive(false);
        if (actor.intentCaption != null) actor.intentCaption.gameObject.SetActive(false);
        var label = plate.Find("BreakLabel"); if (label != null) label.gameObject.SetActive(false);

        var view = plate.GetComponent<MonsterIntentView>();
        if (view == null) view = Undo.AddComponent<MonsterIntentView>(plate.gameObject);
        view.actor = actor;
        view.icons = Sprites();
        view.icon = Image(plate, "IntentIcon");
        Set(view.icon.rectTransform, 0, 10, 58, 58);
        view.icon.preserveAspect = true;
        view.icon.sprite = view.icons[0];
        view.secondaryIcon = Image(plate, "SecondaryIntentIcon");
        Set(view.secondaryIcon.rectTransform, 29, 6, 30, 30);
        view.secondaryIcon.preserveAspect = true;
        view.secondaryIcon.gameObject.SetActive(false);
        view.amount = Text(actor, plate, "IntentAmount", 0, -29, 144, 28, 23);
        view.amount.text = "";
        view.cancelled = Text(actor, plate, "CancelledIntent", 21, 20, 32, 36, 31);
        view.cancelled.color = new Color(1f, .8f, .64f);
        view.cancelled.text = "×";
        view.cancelled.gameObject.SetActive(false);
        if (actor.breakFill != null)
        {
            var track = actor.breakFill.transform.parent.GetComponent<UnityEngine.UI.Image>();
            Set(track.rectTransform, 0, -48, 72, 5);
            track.color = new Color(.08f, .07f, .08f, .7f);
            Set(actor.breakFill.rectTransform, 0, 0, 72, 5);
            actor.breakFill.color = new Color(.92f, .79f, .48f);
        }
        actor.intentIcons = view;
        foreach (var graphic in plate.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
            graphic.raycastTarget = graphic.gameObject == plate.gameObject;
        EditorUtility.SetDirty(view);
        EditorUtility.SetDirty(actor);
    }

    static Sprite[] Sprites()
    {
        string path = Folder + "MonsterIntentAtlas_v1.png";
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) throw new System.InvalidOperationException("Intent atlas missing");
        if (!importer.isReadable || importer.npotScale != TextureImporterNPOTScale.None || importer.mipmapEnabled || importer.textureCompression != TextureImporterCompression.Uncompressed)
        {
            importer.textureType = TextureImporterType.Default;
            importer.isReadable = true;
            importer.alphaIsTransparency = true;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.maxTextureSize = 2048;
            importer.SaveAndReimport();
        }
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        var sprites = new Sprite[8];
        Color32[] pixels = texture.GetPixels32();
        for (int i = 0; i < sprites.Length; i++)
        {
            string asset = Folder + "Intent" + Names[i] + "_v1.asset";
            sprites[i] = AssetDatabase.LoadAssetAtPath<Sprite>(asset);
            if (sprites[i] != null) continue;
            int x0 = Mathf.RoundToInt(i % 4 * texture.width / 4f), x1 = Mathf.RoundToInt((i % 4 + 1) * texture.width / 4f);
            int y0 = i < 4 ? texture.height / 2 : 0, y1 = i < 4 ? texture.height : texture.height / 2;
            int left = x1, right = x0, bottom = y1, top = y0;
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++)
                if (pixels[y * texture.width + x].a > 32) { left = Mathf.Min(left, x); right = Mathf.Max(right, x); bottom = Mathf.Min(bottom, y); top = Mathf.Max(top, y); }
            if (right < left || top < bottom) throw new System.InvalidOperationException("Empty intent cell " + i);
            var rect = new Rect(left, bottom, right - left + 1, top - bottom + 1);
            sprites[i] = Sprite.Create(texture, rect, new Vector2(.5f, .5f), 100, 0, SpriteMeshType.FullRect);
            sprites[i].name = "Intent" + Names[i];
            AssetDatabase.CreateAsset(sprites[i], asset);
        }
        return sprites;
    }

    static UnityEngine.UI.Image Image(Transform parent, string name)
    {
        var child = parent.Find(name);
        if (child != null) return child.GetComponent<UnityEngine.UI.Image>();
        var go = new GameObject(name, typeof(RectTransform), typeof(UnityEngine.UI.Image));
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        return go.GetComponent<UnityEngine.UI.Image>();
    }

    static TMP_Text Text(BattleActorView actor, Transform parent, string name, float x, float y, float w, float h, float size)
    {
        var child = parent.Find(name);
        TMP_Text text;
        if (child != null) text = child.GetComponent<TMP_Text>();
        else
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            text = go.GetComponent<TMP_Text>();
        }
        Set(text.rectTransform, x, y, w, h);
        text.font = actor.hpText.font;
        text.fontSharedMaterial = actor.hpText.fontSharedMaterial;
        text.color = new Color(1f, .94f, .8f);
        text.fontSize = size;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Center;
        text.enableAutoSizing = true;
        text.fontSizeMin = 16;
        text.fontSizeMax = size;
        text.raycastTarget = false;
        return text;
    }

    static void Set(RectTransform rect, float x, float y, float w, float h)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(w, h);
    }
}
#endif
