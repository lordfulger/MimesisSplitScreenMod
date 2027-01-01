using System;
using System.Collections.Generic;
using MelonLoader;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SplitScreen
{
    /// <summary>
    /// Player 2's menu drawn with the game's own Esc menu: a second copy of it on player 2's part of
    /// the screen, with the rows relabelled. It is a picture only; P2Menu decides what the rows do.
    /// </summary>
    internal static class P2MenuLook
    {
        public const int MaxRows = 5;

        private static UIPrefab_InGameMenu_new _menu;
        private static readonly List<Transform> _rows = new List<Transform>();
        private static readonly List<TMP_Text[]> _labels = new List<TMP_Text[]>();
        private static TextMeshProUGUI _sheet, _hint;
        private static int _lit = -1;
        private static bool _failed;
        private static Transform _triedFor;

        /// <summary>True when the game's menu could be copied and is on screen.</summary>
        public static bool Showing => _menu != null && _menu.gameObject.activeInHierarchy;

        public static void Open()
        {
            try
            {
                if (_menu == null && !Build()) return;
                _lit = -1;
                _menu.transform.SetAsLastSibling();
                _menu.Show();
            }
            catch (Exception e) { Fail(e); }
        }

        public static void Close()
        {
            try
            {
                if (_menu == null || !_menu.gameObject.activeSelf) return;
                Light(-1);
                _menu.CancelClipPlayback();
                _menu.gameObject.SetActive(false);
            }
            catch (Exception e) { Fail(e); }
        }

        /// <summary>Put these rows on the menu, with one of them highlighted; or a sheet of text instead of rows.</summary>
        public static void Set(IList<string> rows, int selected, string sheet, string hint)
        {
            if (_menu == null) return;
            try
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    bool on = sheet == null && i < rows.Count;
                    if (_rows[i].gameObject.activeSelf != on) { if (i == _lit) Light(-1); _rows[i].gameObject.SetActive(on); }
                    if (on) foreach (var t in _labels[i]) if (t != null && t.text != rows[i]) t.text = rows[i];
                }
                if (_sheet.gameObject.activeSelf != (sheet != null)) _sheet.gameObject.SetActive(sheet != null);
                if (sheet != null && _sheet.text != sheet) _sheet.text = sheet;
                if (_hint.text != hint) _hint.text = hint;
                int want = sheet == null ? selected : -1;
                if (want != _lit) Light(want);
            }
            catch (Exception e) { Fail(e); }
        }

        /// <summary>The game lights a row when the mouse is over it; tell the row exactly that.</summary>
        private static void Light(int row)
        {
            if (EventSystem.current == null) return;
            var at = new PointerEventData(EventSystem.current);
            if (_lit >= 0 && _lit < _rows.Count) Send(_rows[_lit], at, false);
            _lit = row;
            if (row >= 0 && row < _rows.Count) Send(_rows[row], at, true);
        }

        private static void Send(Transform row, PointerEventData at, bool enter)
        {
            var button = row.GetComponentInChildren<Button>(true);
            if (button == null) return;
            if (enter) ExecuteEvents.Execute(button.gameObject, at, ExecuteEvents.pointerEnterHandler);
            else ExecuteEvents.Execute(button.gameObject, at, ExecuteEvents.pointerExitHandler);
        }

        private static void Fail(Exception e)
        {
            if (!_failed) MelonLogger.Warning("the game's menu could not be copied for player 2, using a plain one: " + e.Message);
            _failed = true;
            try { if (_menu != null) UnityEngine.Object.Destroy(_menu.gameObject); } catch { }
            _menu = null; _rows.Clear(); _labels.Clear(); _lit = -1;
        }

        private static bool Build()
        {
            var root = P2GameHud.Root;
            var ui = Hub.s != null ? Hub.s.uiman : null;
            if (root == null || ui == null || ui.prefab_InGameMenu_new == null) return false;
            if (_failed && _triedFor == root) return false;
            _triedFor = root; _failed = false;
            _rows.Clear(); _labels.Clear(); _lit = -1;

            var go = UnityEngine.Object.Instantiate(ui.prefab_InGameMenu_new, root, false);
            go.name = "SplitScreen Player 2 menu";
            _menu = go.GetComponent<UIPrefab_InGameMenu_new>();
            if (_menu == null) { UnityEngine.Object.Destroy(go); throw new Exception("unknown menu"); }
            // Its script frees the mouse pointer and fills in player 1's friends; only the picture is wanted.
            _menu.enabled = false;
            foreach (var r in go.GetComponentsInChildren<GraphicRaycaster>(true)) UnityEngine.Object.DestroyImmediate(r);
            if (!go.activeSelf) go.SetActive(true);
            if (!go.activeSelf) go.SetActive(true); // the game's screens switch themselves off the first time
            Canvas.ForceUpdateCanvases();

            Transform first = _menu.UE_UI_MenuTextButton_Continue.transform;
            Transform model = _menu.UE_UI_MenuTextButton_Settings.transform;
            Transform last = _menu.UE_UI_MenuTextButton_Exit.transform;
            Transform parent = model.parent;
            var layout = parent.GetComponent<LayoutGroup>();
            bool byLayout = layout != null && layout.enabled;
            Vector3 start = parent.InverseTransformPoint(first.position);
            Vector3 step = parent.InverseTransformPoint(last.position) - model.localPosition;
            start.x = model.localPosition.x; step.x = 0f; step.z = 0f;

            int index = model.GetSiblingIndex();
            for (int i = 0; i < MaxRows; i++)
            {
                var row = UnityEngine.Object.Instantiate(model.gameObject, parent).transform;
                row.name = "SplitScreen row " + i;
                foreach (var l in row.GetComponentsInChildren<UIApplyL10N>(true)) UnityEngine.Object.DestroyImmediate(l);
                foreach (var m in row.GetComponentsInChildren<UIElementMarker>(true)) UnityEngine.Object.DestroyImmediate(m);
                row.SetSiblingIndex(index + 1 + i);
                if (!byLayout) row.localPosition = start + step * i;
                var labels = row.GetComponentsInChildren<TMP_Text>(true);
                foreach (var t in labels) { t.textWrappingMode = TextWrappingModes.NoWrap; t.overflowMode = TextOverflowModes.Overflow; }
                // some rows carry a ">" of their own next to the label; leave that one alone
                var texts = new List<TMP_Text>();
                foreach (var t in labels) if (t.text != null && t.text.Trim().Length > 1) texts.Add(t);
                _labels.Add(texts.Count > 0 ? texts.ToArray() : labels);
                _rows.Add(row);
            }
            if (_labels[0].Length == 0) throw new Exception("no text on its rows");

            Hide(first); Hide(model); Hide(last);
            Hide(Of(_menu.UE_UI_MenuTextButton_InviteFriends)); Hide(Of(_menu.UE_UI_Button_TextBox)); Hide(Of(_menu.UE_feedbackButton));
            if (_menu.UE_UI_Text_Version != null) Hide(_menu.UE_UI_Text_Version.transform.parent);
            Hide(_menu.UE_UI_PlayerList2); Hide(_menu.UE_UI_PlayerList3); Hide(_menu.UE_UI_PlayerList4);
            NameRow(_menu.UE_UI_PlayerList1);

            var like = _labels[0][0];
            _sheet = NewText("controls", like, new Vector2(0.05f, 0.1f), new Vector2(0.95f, 0.8f), TextAlignmentOptions.TopLeft);
            _sheet.enableAutoSizing = true; _sheet.fontSizeMin = 6f; _sheet.fontSizeMax = like.fontSize;
            _sheet.gameObject.SetActive(false);
            _hint = NewText("hint", like, new Vector2(0.45f, 0.02f), new Vector2(0.97f, 0.08f), TextAlignmentOptions.Right);
            _hint.fontSize = like.fontSize * 0.65f;

            P2GameHud.SetLayer(go.transform);
            go.SetActive(false);
            return true;
        }

        private static TextMeshProUGUI NewText(string name, TMP_Text like, Vector2 min, Vector2 max, TextAlignmentOptions align)
        {
            var go = new GameObject("SplitScreen " + name, typeof(RectTransform));
            go.transform.SetParent(_menu.transform, false);
            var r = (RectTransform)go.transform;
            r.anchorMin = min; r.anchorMax = max; r.offsetMin = r.offsetMax = Vector2.zero;
            var t = go.AddComponent<TextMeshProUGUI>();
            t.font = like.font; t.fontSharedMaterial = like.fontSharedMaterial; t.fontSize = like.fontSize; t.color = Color.white;
            t.alignment = align; t.raycastTarget = false; t.richText = true;
            var ignore = go.AddComponent<LayoutElement>(); ignore.ignoreLayout = true;
            return t;
        }

        /// <summary>The top of the menu lists the players; on player 2's it shows player 2.</summary>
        private static void NameRow(Transform list)
        {
            if (list == null) return;
            var info = list.GetComponent<UIPrefab_InGameMenuPlayerInfo>();
            if (info == null) { Hide(list); return; }
            if (!list.gameObject.activeSelf) list.gameObject.SetActive(true);
            if (!list.gameObject.activeSelf) list.gameObject.SetActive(true);
            if (info.UE_UI_Text != null) info.UE_UI_Text.text = P2Manager.Session != null ? P2Manager.Session.Name : "Player 2";
            if (info.UE_ProfileImage != null) info.UE_ProfileImage.enabled = false; // no Steam account, no picture
            Hide(Of(info.UE_UI_Button_Icon_volume)); Hide(Of(info.UE_UI_Button_IconBox_kick)); Hide(Of(info.UE_Button_Info));
            if (info.UE_UI_Slider != null) Hide(info.UE_UI_Slider.transform);
            info.enabled = false;
        }

        private static Transform Of(Component c) { return c != null ? c.transform : null; }
        private static void Hide(Transform t) { if (t != null) t.gameObject.SetActive(false); }
    }
}
