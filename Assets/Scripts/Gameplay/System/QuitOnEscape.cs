using UnityEngine;
using UnityEngine.EventSystems;
using TMPro;

public class QuitOnEscape : MonoBehaviour
{
    private float quitUntil;

    private void Update()
    {
        if (!Application.isEditor && Input.GetKeyDown(KeyCode.F11))
            Screen.fullScreenMode = Screen.fullScreen ? FullScreenMode.Windowed : FullScreenMode.FullScreenWindow;

        if (!Input.GetKeyDown(KeyCode.Escape)) return;
        if (FindFirstObjectByType<ScenarioMenu>()) return;
        if (FindFirstObjectByType<MissionConsole>())
        {
            quitUntil = 0;
            return;
        }
        var selected = EventSystem.current?.currentSelectedGameObject;
        if (selected && (selected.GetComponentInParent<TMP_InputField>() ||
                         selected.GetComponentInParent<TMP_Dropdown>()))
        {
            quitUntil = 0;
            return;
        }

        if (Time.unscaledTime >= quitUntil)
        {
            quitUntil = Time.unscaledTime + 2f;
            return;
        }

        Application.Quit();
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#endif
    }

    private void OnDisable() => quitUntil = 0;

    private void OnGUI()
    {
        if (Time.unscaledTime < quitUntil)
            GUI.Box(new Rect((Screen.width - 300) / 2f, 12, 300, 26), "Press Esc again to quit. Unsaved flight will be lost.");
    }
}
