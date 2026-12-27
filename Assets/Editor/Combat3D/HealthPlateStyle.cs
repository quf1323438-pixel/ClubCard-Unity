#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using TMPro;

// Presentation only: retains BattleActorView's live HP, block and selection bindings.
public static class HealthPlateStyle
{
    const string Folder = "Assets/Art/BattleUI/Health";

    public static void Apply(BattleActorView actor)
    {
        if (actor == null || actor.infoPlate == null) return;
        Undo.RegisterFullObjectHierarchyUndo(actor.infoPlate.gameObject, "Style battle health plate");
        Undo.RecordObject(actor, "Style battle health plate");
        Sprite frame = AssetDatabase.LoadAssetAtPath<Sprite>(Folder + "/PaintedHealthTrack.asset");
        Sprite fill = AssetDatabase.LoadAssetAtPath<Sprite>(Folder + "/PaintedHealthFill.asset");
        Sprite guardedFill = AssetDatabase.LoadAssetAtPath<Sprite>(Folder + "/SilverHealthFill.asset");
        if (frame == null || fill == null || guardedFill == null) throw new System.InvalidOperationException("Painted health sprites are missing.");
        actor.normalHealthSprite = fill;
        actor.guardedHealthSprite = guardedFill;
        Sprite shield = Shape("Shield", true);
        float width = actor.IsPlayer ? 180 : 154;
        Set(actor.infoPlate, 0, 0, width, 28);
        actor.footOffset = new Vector2(0, -25);
        actor.frameIdle = Color.white;
        actor.frameSelected = new Color(1.15f, 1.05f, .95f, 1);
        var plateFrame = actor.infoPlate.GetComponent<UnityEngine.UI.Image>();
        plateFrame.color = Color.clear;
        var back = actor.infoPlate.Find("Back").GetComponent<UnityEngine.UI.Image>();
        Set(back.rectTransform, 0, 0, width - 3, 43);
        back.enabled = false;

        Set(actor.nameText.rectTransform, 10, -27, width - 16, 18);
        StyleText(actor.nameText, 14, new Color(.91f, .88f, .8f));
        actor.nameText.fontStyle = FontStyles.Normal;
        actor.nameText.enableAutoSizing = true;
        actor.nameText.fontSizeMin = 12;
        actor.nameText.fontSizeMax = 14;
        actor.nameText.gameObject.SetActive(false);

        var block = actor.blockText.transform.parent.GetComponent<UnityEngine.UI.Image>();
        Set(block.rectTransform, -width / 2 - 10, 0, 23, 25);
        block.sprite = shield;
        block.type = UnityEngine.UI.Image.Type.Simple;
        block.color = new Color(.45f, .73f, .77f);
        var shieldInset = ChildImage(block.transform, "ShieldInset");
        Set(shieldInset.rectTransform, 0, .5f, 20, 22);
        shieldInset.sprite = shield;
        shieldInset.color = new Color(.1f, .14f, .16f);
        shieldInset.transform.SetAsFirstSibling();
        Set(actor.blockText.rectTransform, 0, 1, 22, 23);
        StyleText(actor.blockText, 15, new Color(.86f, .9f, .86f));
        actor.blockText.transform.SetAsLastSibling();
        actor.blockIndicator = block.gameObject;
        block.gameObject.SetActive(false);

        var track = actor.hpFill.transform.parent.GetComponent<UnityEngine.UI.Image>();
        float barWidth = width;
        Set(track.rectTransform, 0, 0, barWidth, 22);
        track.sprite = frame;
        track.type = UnityEngine.UI.Image.Type.Simple;
        track.color = actor.frameIdle;
        actor.infoFrame = track;
        var well = ChildImage(track.transform, "HealthWell");
        well.enabled = false;
        Set(actor.hpFill.rectTransform, 0, 0, barWidth - 13, 13);
        actor.hpFill.sprite = fill;
        actor.hpFill.type = UnityEngine.UI.Image.Type.Filled;
        actor.hpFill.fillMethod = UnityEngine.UI.Image.FillMethod.Horizontal;
        actor.hpFill.fillOrigin = 0;
        actor.hpFill.color = Color.white;
        Set(actor.hpText.rectTransform, 0, 0, barWidth - 6, 21);
        StyleText(actor.hpText, 14, Color.white);
        var numberMaterial = AssetDatabase.LoadAssetAtPath<Material>(Folder + "/HealthNumberOutline.mat");
        if (numberMaterial == null && actor.hpText.fontSharedMaterial != null)
        {
            numberMaterial = new Material(actor.hpText.fontSharedMaterial);
            numberMaterial.name = "HealthNumberOutline";
            numberMaterial.SetFloat("_OutlineWidth", .2f);
            numberMaterial.SetColor("_OutlineColor", Color.black);
            numberMaterial.EnableKeyword("OUTLINE_ON");
            AssetDatabase.CreateAsset(numberMaterial, Folder + "/HealthNumberOutline.mat");
        }
        if (numberMaterial != null) actor.hpText.fontSharedMaterial = numberMaterial;
        actor.hpText.fontStyle = FontStyles.Bold;
        actor.hpText.transform.SetAsLastSibling();
        Set(actor.statusText.rectTransform, 0, -27, width + 28, 20);
        StyleText(actor.statusText, 13, new Color(.9f, .72f, .43f));
        actor.statusText.enableAutoSizing = true;
        actor.statusText.fontSizeMin = 10;
        actor.statusText.fontSizeMax = 13;
        foreach (var graphic in actor.infoPlate.GetComponentsInChildren<UnityEngine.UI.Graphic>(true)) graphic.raycastTarget = false;
        EditorUtility.SetDirty(actor);
    }

    static void Set(RectTransform rect, float x, float y, float w, float h)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(w, h);
        rect.localScale = Vector3.one;
    }

    static void StyleText(TMP_Text text, float size, Color color)
    {
        text.fontSize = size;
        text.color = color;
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
    }

    static UnityEngine.UI.Image ChildImage(Transform parent, string name)
    {
        var existing = parent.Find(name);
        if (existing != null) return existing.GetComponent<UnityEngine.UI.Image>();
        var go = new GameObject(name, typeof(RectTransform), typeof(UnityEngine.UI.Image));
        Undo.RegisterCreatedObjectUndo(go, "Add health decoration");
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        return go.GetComponent<UnityEngine.UI.Image>();
    }

    static Sprite Shape(string name, bool shield)
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Art/BattleUI", "Health");
        string path = Folder + "/" + name + ".png";
        if (!System.IO.File.Exists(path))
        {
            const int n = 32;
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false);
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                bool inside = shield ? y >= Mathf.Abs(x - 15.5f) * .72f && y < 29 && x > 2 && x < 29
                    : x + y >= 5 && x + (31 - y) >= 5 && (31 - x) + y >= 5 && (31 - x) + (31 - y) >= 5;
                texture.SetPixel(x, y, inside ? Color.white : Color.clear);
            }
            texture.Apply();
            System.IO.File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spriteBorder = shield ? Vector4.zero : new Vector4(6, 6, 6, 6);
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }
}
#endif
