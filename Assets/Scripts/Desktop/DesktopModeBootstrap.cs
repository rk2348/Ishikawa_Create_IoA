using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

/// <summary>
/// 起動時に VR ヘッドセットの有無を判定し、無ければ各シーンにデスクトップ操作（DesktopPlayer）を差し込む。
/// シーンやプレハブを編集しなくても動くよう、RuntimeInitializeOnLoadMethod で自動生成する。
/// 起動引数 -desktop / -vr でモードを強制できる。
/// </summary>
public class DesktopModeBootstrap : MonoBehaviour
{
    public const string Version = "v1.1";

    public static bool IsDesktopMode { get; private set; }

    private static DesktopModeBootstrap instance;
    private bool? desktop;
    private int lastSceneHandle = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Init()
    {
        if (instance != null) return;
        var go = new GameObject("[DesktopModeBootstrap]");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<DesktopModeBootstrap>();
    }

    private void Awake()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
        StartCoroutine(SetupScene());
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Single) StartCoroutine(SetupScene());
    }

    private IEnumerator SetupScene()
    {
        // XR サブシステムの起動とシーン内オブジェクトの Start を待つ
        yield return null;
        yield return null;

        Scene scene = SceneManager.GetActiveScene();
        if (scene.handle == lastSceneHandle) yield break;
        lastSceneHandle = scene.handle;

        if (desktop == null)
        {
            desktop = DetectDesktop();
            IsDesktopMode = desktop.Value;
            Debug.Log($"[金沢ブシ] プレイモード: {(IsDesktopMode ? "デスクトップ" : "VR")}");
        }

        if (desktop.Value) DesktopPlayer.Attach();
    }

    private static bool DetectDesktop()
    {
        foreach (string arg in System.Environment.GetCommandLineArgs())
        {
            if (arg == "-desktop") return true;
            if (arg == "-vr") return false;
        }

        if (XRSettings.isDeviceActive) return false;

        var displays = new List<XRDisplaySubsystem>();
        SubsystemManager.GetSubsystems(displays);
        foreach (XRDisplaySubsystem display in displays)
        {
            if (display.running) return false;
        }
        return true;
    }
}
