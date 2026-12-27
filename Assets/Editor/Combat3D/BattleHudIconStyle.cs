#if UNITY_EDITOR
using UnityEngine;
using UnityEditor;
using TMPro;
public static class BattleHudIconStyle
{
 const string Folder="Assets/Art/BattleUI/HudIcons/";
 public static void Apply(BattleHudView h)
 {
  var tex=AssetDatabase.LoadAssetAtPath<Texture2D>(Folder+"BattleHudAtlas_v1.png");
  var imp=(TextureImporter)AssetImporter.GetAtPath(Folder+"BattleHudAtlas_v1.png");imp.npotScale=TextureImporterNPOTScale.None;imp.mipmapEnabled=false;imp.textureCompression=TextureImporterCompression.Uncompressed;imp.maxTextureSize=2048;imp.SaveAndReimport();
  var s=new Sprite[12];for(int i=0;i<12;i++){string p=Folder+"HudIcon"+i+".asset";s[i]=AssetDatabase.LoadAssetAtPath<Sprite>(p);if(s[i]==null){float w=tex.width/4f,hh=tex.height/3f;s[i]=Sprite.Create(tex,new Rect(Mathf.Round(i%4*w),Mathf.Round((2-i/4)*hh),Mathf.Floor(w),Mathf.Floor(hh)),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);AssetDatabase.CreateAsset(s[i],p);}}
  var mana=h.manaLabel.transform.parent; Clean(mana,h.manaLabel.transform);Icon(mana,s[0],110);h.manaLabel.rectTransform.anchoredPosition=Vector2.zero;h.manaLabel.rectTransform.sizeDelta=new Vector2(100,42);h.manaLabel.fontSize=28;h.manaLabel.transform.SetAsLastSibling();if(h.manaPipRoot!=null)h.manaPipRoot.gameObject.SetActive(false);Place((RectTransform)mana,new Vector2(0,0),new Vector2(110,205),new Vector2(130,130));
  Pile(h.drawButton,h.drawCountLabel,s[1],new Vector2(0,0),new Vector2(72,70));Pile(h.discardButton,h.discardCountLabel,s[2],new Vector2(1,0),new Vector2(-72,70));Pile(h.exhaustButton,h.exhaustCountLabel,s[3],new Vector2(1,0),new Vector2(-175,65));
  var end=h.endTurnButton.transform;Clean(end,null);var ei=Icon(end,s[4],90);ei.raycastTarget=true;h.endTurnButton.targetGraphic=ei;Label(end,"EndLabel","턴 종료",new Vector2(0,-48),22,h.manaLabel);Place((RectTransform)end,new Vector2(1,0),new Vector2(-110,220),new Vector2(150,130));
  Icon(h.goldLabel.transform.parent,s[6],35,new Vector2(-60,0));var coin=h.goldLabel.transform.parent.Find("Coin");if(coin!=null)coin.gameObject.SetActive(false);
  ButtonIcon(h.mapButton,s[7],h.manaLabel);ButtonIcon(h.settingsButton,s[8],h.manaLabel);
  if(h.passiveChip!=null){var old=h.passiveChip.transform.Find("Fill");if(old!=null)old.gameObject.SetActive(false);var bg=h.passiveChip.GetComponent<UnityEngine.UI.Image>();if(bg!=null)bg.color=Color.clear;Icon(h.passiveChip.transform,s[10],46,new Vector2(-110,0));}
  var cue=h.cueStatus.transform.parent;var fill=cue.Find("Fill");if(fill!=null)fill.gameObject.SetActive(false);var pin=cue.Find("Pin");if(pin!=null)pin.gameObject.SetActive(false);var title=cue.Find("Title");if(title!=null)title.gameObject.SetActive(false);var ci=cue.GetComponent<UnityEngine.UI.Image>();if(ci!=null)ci.color=Color.clear;Icon(cue,s[5],52,new Vector2(0,57));h.cueStatus.color=new Color(1,.92f,.7f);
  if(h.propRoot!=null)Icon(h.propRoot.parent,s[9],36,new Vector2(-210,0));
  EditorUtility.SetDirty(h);
 }
 static void Pile(UnityEngine.UI.Button b,TMP_Text count,Sprite s,Vector2 anchor,Vector2 pos){if(b==null)return;Clean(b.transform,count.transform);var icon=Icon(b.transform,s,82);icon.raycastTarget=true;b.targetGraphic=icon;Place((RectTransform)b.transform,anchor,pos,new Vector2(100,100));count.rectTransform.anchoredPosition=new Vector2(27,-32);count.rectTransform.sizeDelta=new Vector2(50,36);count.fontSize=26;count.color=Color.white;count.transform.SetAsLastSibling();}
 static void ButtonIcon(UnityEngine.UI.Button b,Sprite s,TMP_Text font){if(b==null)return;foreach(var t in b.GetComponentsInChildren<TMP_Text>())t.gameObject.SetActive(false);var im=b.GetComponent<UnityEngine.UI.Image>();if(im!=null)im.color=Color.clear;var icon=Icon(b.transform,s,40);icon.raycastTarget=true;b.targetGraphic=icon;}
 static void Clean(Transform root,Transform keep){var im=root.GetComponent<UnityEngine.UI.Image>();if(im!=null)im.color=Color.clear;foreach(Transform c in root)if(c!=keep&&c.name!="HudArt")c.gameObject.SetActive(false);}
 static UnityEngine.UI.Image Icon(Transform p,Sprite s,float size,Vector2 pos=default){var t=p.Find("HudArt");var go=t!=null?t.gameObject:new GameObject("HudArt",typeof(RectTransform),typeof(UnityEngine.UI.Image));go.transform.SetParent(p,false);go.SetActive(true);var im=go.GetComponent<UnityEngine.UI.Image>();im.sprite=s;im.preserveAspect=true;im.raycastTarget=false;Place(im.rectTransform,new Vector2(.5f,.5f),pos,new Vector2(size,size));go.transform.SetAsFirstSibling();return im;}
 static void Label(Transform p,string n,string value,Vector2 pos,float size,TMP_Text sample){var go=new GameObject(n,typeof(RectTransform),typeof(TextMeshProUGUI));go.transform.SetParent(p,false);var t=go.GetComponent<TMP_Text>();t.font=sample.font;t.fontSharedMaterial=sample.fontSharedMaterial;t.text=value;t.fontSize=size;t.color=Color.white;t.alignment=TextAlignmentOptions.Center;t.raycastTarget=false;Place(t.rectTransform,new Vector2(.5f,.5f),pos,new Vector2(140,30));}
 static void Place(RectTransform r,Vector2 a,Vector2 p,Vector2 z){r.anchorMin=r.anchorMax=a;r.pivot=new Vector2(.5f,.5f);r.anchoredPosition=p;r.sizeDelta=z;}
}
#endif
