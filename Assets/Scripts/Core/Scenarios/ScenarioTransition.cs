using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Same isolation boundary as MissionSession. Don't destroy the old sandbox until
// the replacement has initialized, restored all references and passed checks.
internal sealed class ScenarioTransition
{
    private static ScenarioTransition pending;
    private readonly ScenarioMenu source;
    private readonly Scene previous;
    private readonly HashSet<GameObject> original;
    private readonly List<GameObject> active = new();
    private readonly float fixedStep;
    private readonly ScenarioData data;
    private readonly string path;
    private readonly bool recovered;
    private ScenarioMenu destination;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => pending = null;

    private ScenarioTransition(ScenarioMenu source, ScenarioData data, string path, bool recovered)
    {
        this.source = source;
        this.path = path;
        this.recovered = recovered;
        this.data = data;
        previous = source.gameObject.scene;
        original = new HashSet<GameObject>(previous.GetRootGameObjects());
        fixedStep = Time.fixedDeltaTime;
    }

    internal static void Load(ScenarioMenu source, ScenarioData data, string path, bool recovered)
    {
        if (pending != null) return;
        var transfer = pending = new ScenarioTransition(source,data,path,recovered);
        try
        {
            TransitionCamera.Begin();
            foreach (var root in transfer.original)
                if (root.activeSelf) { transfer.active.Add(root); root.SetActive(false); }
            SceneManager.sceneLoaded += transfer.Loaded;
            if (SceneManager.LoadSceneAsync(transfer.previous.buildIndex,LoadSceneMode.Additive) == null)
                throw new InvalidOperationException("Simulation scene is missing from Build Settings.");
        }
        catch (Exception error) { transfer.Rollback(default,error); }
    }

    internal static void Prepare(Scene scene)
    {
        if (pending == null || pending.data == null || scene.path != pending.previous.path) return;
        foreach (var b in UnityEngine.Object.FindObjectsByType<NBody>(FindObjectsSortMode.None))
            if (b.gameObject.scene == scene && !b.isCentralBody && b.CompareTag("Satellite")) b.gameObject.SetActive(false);
    }

    internal static bool Bind(ScenarioMenu menu)
    {
        if (pending == null || menu.gameObject.scene == pending.previous) return false;
        pending.destination = menu;
        return true;
    }

    private void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (scene == previous || scene.path != previous.path) return;
        SceneManager.sceneLoaded -= Loaded;
        try
        {
            SceneManager.SetActiveScene(scene);
            foreach (var root in previous.GetRootGameObjects())
                if (!original.Contains(root)) SceneManager.MoveGameObjectToScene(root,scene);
            if (!destination) throw new InvalidOperationException("The replacement simulation did not initialize.");
            destination.Restore(data,path,recovered);
            TransitionCamera.End();
            SceneManager.UnloadSceneAsync(previous);
            pending = null;
        }
        catch (Exception error) { Rollback(scene,error); }
    }

    private void Rollback(Scene scene, Exception error)
    {
        SceneManager.sceneLoaded -= Loaded;
        pending = null;
        TransitionCamera.End();
        SceneManager.SetActiveScene(previous);
        if (scene.IsValid())
        {
            foreach (var root in scene.GetRootGameObjects()) root.SetActive(false);
            SceneManager.UnloadSceneAsync(scene);
        }
        Time.fixedDeltaTime = fixedStep;
        Time.timeScale = 0;
        foreach (var root in active) if (root) root.SetActive(true);
        source.Failure(error);
    }
}
