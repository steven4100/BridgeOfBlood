using UnityEngine;

/// <summary>
/// Scene-authored singleton for a <see cref="MonoBehaviour"/>. One instance is expected in the loaded scene.
/// Subclasses that override <see cref="Awake"/> must call <c>base.Awake()</c>.
/// </summary>
public abstract class Singleton<T> : MonoBehaviour where T : Singleton<T>
{
    public static T Instance { get; private set; }

    protected virtual void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = (T)this;
    }

    protected virtual void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }
}
