using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal static class FlightHud
{
    internal static void Disclosure(Button button,string title,bool open)
    {
        if (!button) return;
        var label=button.GetComponentInChildren<TMP_Text>(true);
        if (label && label.text!=title) label.text=title;
        var caret=button.transform.Find("Disclosure");
        if (caret) caret.localScale=new Vector3(1,open ? -1 : 1,1);
        if (button.image) button.image.color=open ? new Color32(14,109,118,142) : new Color32(19,49,63,104);
    }
}
