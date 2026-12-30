using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Only one scene simulates at a time. Keep the actual sandbox objects for the return trip.</summary>
internal sealed class MissionSession
{
    private static MissionSession current;
    private readonly MissionConsole sandbox;
    private readonly Scene home;
    private readonly HashSet<GameObject> roots;
    private readonly List<GameObject> active = new();
    private readonly float fixedStep;
    private MissionDefinition mission;
    private MissionConsole flight;

    private MissionSession(MissionConsole source, MissionDefinition definition)
    {
        sandbox = source;
        mission = definition;
        home = source.gameObject.scene;
        roots = new HashSet<GameObject>(home.GetRootGameObjects());
        fixedStep = Time.fixedDeltaTime;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => current = null;

    public static bool Suspended(Scene scene) => current != null && current.home == scene;

    public static void Start(MissionConsole source, MissionDefinition definition)
    {
        if (current != null) return;
        current = new MissionSession(source, definition);
        TransitionCamera.Begin();
        foreach (var root in current.roots)
        {
            if (!root.activeSelf) continue;
            current.active.Add(root);
            root.SetActive(false);
        }
        current.Load();
    }

    // Called by the additive scene's bootstrap before BodyService discovers its bodies.
    public static MissionDefinition Prepare(Scene scene)
    {
        if (current == null || scene == current.home || scene.path != current.home.path) return null;
        foreach (var body in Object.FindObjectsByType<NBody>(FindObjectsSortMode.None))
            if (body.gameObject.scene == scene && !body.isCentralBody) body.gameObject.SetActive(false);
        return current.mission;
    }

    public static void Bind(MissionConsole console)
    {
        current.flight = console;
        console.RestoreDesignsFrom(current.sandbox);
    }

    private void Load()
    {
        SceneManager.sceneLoaded += Loaded;
        SceneManager.LoadSceneAsync(home.buildIndex, LoadSceneMode.Additive);
    }

    private void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (scene == home || scene.path != home.path) return;
        SceneManager.sceneLoaded -= Loaded;
        SceneManager.SetActiveScene(scene);
        // Objects created by Awake before activation belong to the old active scene.
        foreach (var root in home.GetRootGameObjects())
            if (!roots.Contains(root)) SceneManager.MoveGameObjectToScene(root, scene);
        try
        {
            flight.Begin(mission);
            TransitionCamera.End();
        }
        catch (System.Exception error)
        {
            Debug.LogException(error);
            Unload(scene, null);
        }
    }

    public static void Leave(MissionDefinition next, bool returnToSandbox = false)
    {
        if (current?.flight == null) return;
        current.Unload(current.flight.gameObject.scene, next, returnToSandbox);
    }

    private void Unload(Scene scene, MissionDefinition next, bool returnToSandbox = false)
    {
        TransitionCamera.Begin();
        if (flight) sandbox.RestoreDesignsFrom(flight);
        flight = null;
        Time.timeScale = 0;
        SceneManager.SetActiveScene(home);
        SceneManager.UnloadSceneAsync(scene).completed += _ =>
        {
            if (next != null)
            {
                mission = next;
                Load();
                return;
            }
            Time.fixedDeltaTime = fixedStep;
            Time.timeScale = 0;
            foreach (var root in active) if (root) root.SetActive(true);
            current = null;
            TransitionCamera.End();
            sandbox.ReturnFromFlight(mission, returnToSandbox);
        };
    }
}
