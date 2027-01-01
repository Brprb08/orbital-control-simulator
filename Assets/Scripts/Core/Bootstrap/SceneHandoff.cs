using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Only one simulation may run. The home scene stays intact until a replacement
// finishes initializing, or for the duration of a mission and its retries.
internal sealed class SceneHandoff
{
    private static SceneHandoff current;
    private Camera backdrop;
    private readonly Scene home;
    private readonly HashSet<GameObject> original;
    private readonly List<GameObject> enabledRoots = new();
    private readonly float fixedStep, timeScale;
    private readonly Action<SimContext> activate;
    private readonly Action<Exception> failed;
    private Scene destination;
    private SimContext initialized;
    private bool loading, fromSave;

    internal MissionRules Mission { get; private set; }
    internal static bool Suspended(Scene scene) => current != null && current.home == scene;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset()
    {
        if (current != null)
        {
            SceneManager.sceneLoaded -= current.Loaded;
            current.HideBackdrop();
        }
        current = null;
    }

    internal SceneHandoff(Scene home, Action<SimContext> activate, Action<Exception> failed)
    {
        this.home = home;
        this.activate = activate;
        this.failed = failed;
        original = new HashSet<GameObject>(home.GetRootGameObjects());
        fixedStep = Time.fixedDeltaTime;
        timeScale = Time.timeScale;
    }

    // Keep the loading camera outside the root sets of both scenes.
    private void ShowBackdrop()
    {
        if (backdrop) return;
        var go = new GameObject("Loading backdrop");
        UnityEngine.Object.DontDestroyOnLoad(go);
        backdrop = go.AddComponent<Camera>();
        backdrop.depth = -1000;
        backdrop.cullingMask = 0;
        backdrop.clearFlags = CameraClearFlags.SolidColor;
        backdrop.backgroundColor = new Color(.01f, .035f, .055f);
    }

    private void HideBackdrop()
    {
        if (backdrop) UnityEngine.Object.Destroy(backdrop.gameObject);
        backdrop = null;
    }

    internal void Load(MissionRules mission = null, bool fromSave = false)
    {
        if (current != null)
        {
            failed(new InvalidOperationException("Another simulation is already loading."));
            return;
        }

        current = this;
        Mission = mission;
        this.fromSave = fromSave;
        try
        {
            if (home.buildIndex < 0)
                throw new InvalidOperationException("Simulation scene is missing from Build Settings.");
            ShowBackdrop();
            foreach (var root in original)
            {
                if (!root.activeSelf) continue;
                enabledRoots.Add(root);
                root.SetActive(false);
            }
            BeginLoad();
        }
        catch (Exception error) { Rollback(error); }
    }

    private void BeginLoad()
    {
        loading = true;
        SceneManager.sceneLoaded += Loaded;
        var operation = SceneManager.LoadSceneAsync(home.buildIndex, LoadSceneMode.Additive);
        if (operation == null) throw new InvalidOperationException("Could not load the simulation scene.");
    }

    // Called by Awake before discovering bodies. A fresh sandbox keeps the scene's
    // satellites, a saved scenario replaces them, and a mission supplies its own fleet.
    internal static SceneHandoff Prepare(Scene scene)
    {
        var transfer = current;
        if (transfer == null || !transfer.loading || !transfer.Matches(scene)) return null;
        if (transfer.Mission != null || transfer.fromSave)
            foreach (var body in UnityEngine.Object.FindObjectsByType<NBody>(FindObjectsSortMode.None))
                if (body.gameObject.scene == scene && !body.isCentralBody &&
                    (transfer.Mission != null || body.CompareTag("Satellite")))
                    body.gameObject.SetActive(false);
        return transfer;
    }

    internal void Initialized(SimContext context) => initialized = context;
    private bool Matches(Scene scene) => scene != home && scene.path == home.path;

    private void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Additive || !Matches(scene)) return;
        SceneManager.sceneLoaded -= Loaded;
        loading = false;
        destination = scene;
        try
        {
            if (!SceneManager.SetActiveScene(scene))
                throw new InvalidOperationException("Could not activate the replacement simulation.");
            // Awake may create root objects before Unity switches the active scene.
            foreach (var root in home.GetRootGameObjects())
                if (!original.Contains(root)) SceneManager.MoveGameObjectToScene(root, scene);

            if (initialized == null)
                throw new InvalidOperationException("The replacement simulation did not initialize.");
            activate(initialized);
            initialized = null;
            if (Mission == null)
            {
                // Commit a sandbox replacement only after all saved state was restored.
                if (SceneManager.UnloadSceneAsync(home) == null)
                    throw new InvalidOperationException("Could not close the previous simulation.");
                current = null;
            }
            HideBackdrop();
        }
        catch (Exception error) { Rollback(error); }
    }

    internal void LeaveMission(MissionRules next, Action returned)
    {
        ShowBackdrop();
        UnloadDestination(() =>
        {
            if (next == null)
            {
                Resume();
                returned();
                return;
            }
            Mission = next;
            try { BeginLoad(); }
            catch (Exception error) { Rollback(error); }
        });
    }

    private void Rollback(Exception error)
    {
        SceneManager.sceneLoaded -= Loaded;
        loading = false;
        initialized = null;
        UnloadDestination(() =>
        {
            Resume();
            failed(error);
        });
    }

    private void UnloadDestination(Action done)
    {
        Time.timeScale = 0;
        SceneManager.SetActiveScene(home);
        if (destination.IsValid() && destination.isLoaded)
        {
            foreach (var root in destination.GetRootGameObjects()) root.SetActive(false);
            var operation = SceneManager.UnloadSceneAsync(destination);
            destination = default;
            if (operation != null)
            {
                operation.completed += _ => done();
                return;
            }
        }
        done();
    }

    private void Resume()
    {
        Time.fixedDeltaTime = fixedStep;
        Time.timeScale = timeScale;
        current = null;
        foreach (var root in enabledRoots) if (root) root.SetActive(true);
        HideBackdrop();
    }
}
