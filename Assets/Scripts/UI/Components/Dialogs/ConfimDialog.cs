using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal enum RemovalScope { Satellite, Plane, Constellation }

public class ConfirmDialog : MonoBehaviour
{
    public GameObject panel;
    public TMP_Text message;
    public Button yesButton;
    public Button noButton;

    private System.Action onConfirm, onClose;
    private Image backdrop;
    private Button[] scopeButtons;
    private (string name, int count)[] choices;
    private RemovalScope selected;
    private bool scopeRowVisible;

    void Awake()
    {
        panel.SetActive(false);
        yesButton.onClick.AddListener(() => { Confirm(); });
        noButton.onClick.AddListener(() => { Cancel(); });
    }

    public void Show(string msg, System.Action confirmAction, System.Action closed = null)
    {
        SetScopeRow(false);
        message.text = msg;
        Open(confirmAction, closed);
    }

    internal void ShowRemoval(string satellite, string plane, int planeCount, string constellation, int total,
        System.Action<RemovalScope> confirm, System.Action closed = null)
    {
        scopeButtons ??= new[]
        {
            MakeButton(RemovalScope.Satellite, -136, 112),
            MakeButton(RemovalScope.Plane, -26, 92),
            MakeButton(RemovalScope.Constellation, 110, 164)
        };
        choices = new[] { (satellite, 1), (plane, planeCount), (constellation, total) };
        SetScopeRow(true);
        SelectScope(RemovalScope.Satellite);
        Open(() => confirm(selected), closed);
    }

    private void Open(System.Action confirmAction, System.Action closed)
    {
        onConfirm = confirmAction;
        onClose = closed;
        // The satellite dropdown sits below the orbit indicators in the HUD hierarchy.
        // Keep the dialog's screen position and bring just the dialog above those indicators.
        var canvas = panel.GetComponentInParent<Canvas>(true);
        if (canvas)
        {
            var root = canvas.rootCanvas.transform;
            if (!backdrop)
            {
                backdrop = new GameObject("Removal backdrop", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                backdrop.transform.SetParent(root, false);
                FlightTheme.Stretch(backdrop.rectTransform);
                backdrop.color = new Color32(3, 11, 20, 160);
            }
            backdrop.gameObject.SetActive(true);
            backdrop.transform.SetAsLastSibling();
            if (panel.transform.parent != root) panel.transform.SetParent(root, true);
            panel.transform.SetAsLastSibling();
        }
        panel.SetActive(true);
        if (noButton) noButton.Select();
    }

    private Button MakeButton(RemovalScope scope, float x, float width)
    {
        var button = Instantiate(noButton, panel.transform);
        button.name = scope.ToString();
        var rect = (RectTransform)button.transform;
        rect.anchoredPosition = new Vector2(x, -5);
        rect.sizeDelta = new Vector2(width, 40);
        var label = button.GetComponentInChildren<TMP_Text>(true);
        label.text = button.name;
        label.fontSize = 18;
        button.onClick.AddListener(() => SelectScope(scope));
        return button;
    }

    private void SetScopeRow(bool visible)
    {
        if (scopeRowVisible == visible) return;
        scopeRowVisible = visible;
        // Expand the existing centered confirmation panel by one row only for constellation members.
        var offset = Vector2.up * (visible ? 30 : -30);
        ((RectTransform)panel.transform).sizeDelta += 2 * offset;
        message.rectTransform.anchoredPosition += offset;
        ((RectTransform)yesButton.transform).anchoredPosition -= offset;
        ((RectTransform)noButton.transform).anchoredPosition -= offset;
        foreach (var button in scopeButtons) button.gameObject.SetActive(visible);
    }

    private void SelectScope(RemovalScope scope)
    {
        selected = scope;
        for (int i = 0; i < scopeButtons.Length; i++)
            scopeButtons[i].targetGraphic.color = i == (int)scope ? FlightTheme.Primary : noButton.targetGraphic.color;
        var choice = choices[(int)scope];
        string count = choice.count == 1 ? "1 satellite" : $"{choice.count} satellites";
        message.text = $"Remove {count}?\n<size=80%><noparse>{choice.name}</noparse></size>";
    }

    private void Confirm()
    {
        var action = onConfirm;
        Cancel();
        action?.Invoke();
    }

    internal void Cancel()
    {
        onConfirm = null;
        if (backdrop) backdrop.gameObject.SetActive(false);
        panel.SetActive(false);
        SetScopeRow(false);
        var closed = onClose;
        onClose = null;
        closed?.Invoke();
    }
}
