using UnityEngine;

/// <summary>
/// デスクトップ PC 用の操作。VR リグ（OVRCameraRig）を止め、カメラと刀をマウスで動かす。
/// 刀は Kinematic Rigidbody を MovePosition / MoveRotation で動かすので、
/// 速度が物理エンジンに伝わり、皿や巻物の OnCollisionEnter（relativeVelocity）がそのまま使える。
/// </summary>
public class DesktopPlayer : MonoBehaviour
{
    [Header("視点")]
    public float eyeHeight = 0f;           // シーンのカメラ位置からの追加の高さ
    public float initialPitch = 5f;
    public float mouseLookSpeed = 0.15f;   // 右ドラッグ時（度 / ピクセル）
    public float keyTurnSpeed = 90f;       // A/D・矢印キー（度 / 秒）
    public float fieldOfView = 70f;

    [Header("刀")]
    public Vector3 gripOffset = new Vector3(0.22f, -0.40f, 0.30f); // カメラから見た手の位置
    public float aimDistance = 1.4f;        // マウスの指す方向に刀先を向ける距離
    public float slashDuration = 0.16f;
    public float slashRadius = 0.6f;

    private Camera cam;
    private Transform camT;
    private Vector3 basePosition;
    private float yaw;
    private float pitch;
    private Vector3 lastMouse;
    private bool cursorFree;

    private Transform blade;
    private Rigidbody bladeRb;
    private Vector3 tipAxisLocal = Vector3.forward; // 柄→刀先（刀ローカル）
    private Vector3 edgeAxisLocal = Vector3.up;     // 刃の幅方向（刀ローカル）
    private Vector3 gripPointLocal;                 // 握る位置（刀ローカル）
    private Vector3 rollUp;
    private Vector3 lastAim;

    /// <summary>画面左上の操作説明を表示するか（F1 で切り替え）</summary>
    public static bool HudVisible = true;

    private float slashT = -1f;
    private float slashSign = 1f;

    public static DesktopPlayer Attach()
    {
        var go = new GameObject("[DesktopPlayer]");
        var player = go.AddComponent<DesktopPlayer>();
        if (!player.Setup())
        {
            Destroy(go);
            return null;
        }
        return player;
    }

    private bool Setup()
    {
        cam = FindPlayerCamera();
        if (cam == null)
        {
            Debug.LogWarning("[金沢ブシ] カメラが見つからないため、デスクトップ操作を開始できません。");
            return false;
        }
        camT = cam.transform;

        DisableVrOnlyBehaviours();

        cam.enabled = true;
        cam.fieldOfView = fieldOfView;
        cam.depth = Mathf.Max(cam.depth, 10f);

        Transform rigRoot = camT.root;
        // シーンに置かれたカメラの位置（VR の目の高さ）をそのまま使う
        basePosition = camT.position;
        yaw = rigRoot.eulerAngles.y;
        pitch = initialPitch;
        lastMouse = Input.mousePosition;
        ApplyCamera();
        rollUp = camT.right; // 刀身の平らな面をカメラに向ける

        SetupBlade();
        ApplyCursor();
        return true;
    }

    private static Camera FindPlayerCamera()
    {
        Camera[] cameras = FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (Camera c in cameras)
        {
            if (c.name == "CenterEyeAnchor") return c;
        }
        if (Camera.main != null) return Camera.main;
        return cameras.Length > 0 ? cameras[0] : null;
    }

    /// <summary>OVR 系のトラッキング処理と、コントローラー姿勢を直接書き込むスクリプトを止める。</summary>
    private static void DisableVrOnlyBehaviours()
    {
        Behaviour[] behaviours = FindObjectsByType<Behaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (Behaviour b in behaviours)
        {
            if (b == null) continue;
            string typeName = b.GetType().Name;
            if (typeName.StartsWith("OVR") || typeName == "ControllerSpeedEffect")
            {
                b.enabled = false;
            }
        }
    }

    private void SetupBlade()
    {
        foreach (Transform t in FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.CompareTag("Blade")) { blade = t; break; }
        }
        if (blade == null)
        {
            Debug.LogWarning("[金沢ブシ] Blade タグの刀が見つかりません。");
            return;
        }

        // コントローラー（親）の位置を柄側の目印にする
        Vector3 handLocal = blade.parent != null ? blade.InverseTransformPoint(blade.parent.position) : Vector3.zero;

        Bounds bounds;
        if (!TryGetLocalMeshBounds(blade, out bounds))
        {
            bounds = new Bounds(Vector3.zero, Vector3.one);
        }

        // 一番長い軸を刀身、二番目を刃の幅とみなす
        Vector3 size = bounds.size;
        int longAxis = 0;
        for (int i = 1; i < 3; i++) if (size[i] > size[longAxis]) longAxis = i;
        int edgeAxis = (longAxis + 1) % 3;
        int other = (longAxis + 2) % 3;
        if (size[other] > size[edgeAxis]) edgeAxis = other;

        float hiltSide = Mathf.Sign(handLocal[longAxis] - bounds.center[longAxis]);
        if (Mathf.Approximately(handLocal[longAxis], bounds.center[longAxis])) hiltSide = -1f;
        float tipSign = -hiltSide;

        tipAxisLocal = Vector3.zero;
        tipAxisLocal[longAxis] = tipSign;
        edgeAxisLocal = Vector3.zero;
        edgeAxisLocal[edgeAxis] = 1f;

        gripPointLocal = bounds.center;
        gripPointLocal[longAxis] = bounds.center[longAxis] - tipSign * bounds.extents[longAxis] * 0.85f;

        // 当たり判定が見た目より極端に小さい場合は刀身に合わせる
        var box = blade.GetComponent<BoxCollider>();
        if (box != null && Volume(box.size) < Volume(bounds.size) * 0.1f)
        {
            box.center = bounds.center;
            box.size = bounds.size;
        }

        bladeRb = blade.GetComponent<Rigidbody>();
        if (bladeRb == null) bladeRb = blade.gameObject.AddComponent<Rigidbody>();
        bladeRb.isKinematic = true;
        bladeRb.useGravity = false;
        bladeRb.constraints = RigidbodyConstraints.None;
        bladeRb.interpolation = RigidbodyInterpolation.Interpolate;
        bladeRb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;

        // コントローラーから外し、マウスで直接動かす
        blade.SetParent(null, true);
        blade.gameObject.SetActive(true);

        lastAim = AimPoint();
        Vector3 pos;
        Quaternion rot;
        ComputeBladePose(out pos, out rot);
        blade.SetPositionAndRotation(pos, rot);
    }

    private static float Volume(Vector3 v) => Mathf.Abs(v.x * v.y * v.z);

    private static bool TryGetLocalMeshBounds(Transform root, out Bounds bounds)
    {
        bounds = default;
        bool found = false;
        foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null) continue;
            Encapsulate(root, mf.transform, mf.sharedMesh.bounds, ref bounds, ref found);
        }
        foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null) continue;
            Encapsulate(root, smr.transform, smr.sharedMesh.bounds, ref bounds, ref found);
        }
        return found;
    }

    private static void Encapsulate(Transform root, Transform meshT, Bounds meshBounds, ref Bounds bounds, ref bool found)
    {
        Vector3 c = meshBounds.center;
        Vector3 e = meshBounds.extents;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
            Vector3 local = root.InverseTransformPoint(meshT.TransformPoint(corner));
            if (!found) { bounds = new Bounds(local, Vector3.zero); found = true; }
            else bounds.Encapsulate(local);
        }
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            cursorFree = !cursorFree;
            ApplyCursor();
        }
        if (!cursorFree && Input.GetMouseButtonDown(0)) Cursor.lockState = CursorLockMode.Confined;
        if (Input.GetKeyDown(KeyCode.F1)) HudVisible = !HudVisible;

        // 視点操作
        Vector3 mouse = Input.mousePosition;
        Vector3 delta = mouse - lastMouse;
        lastMouse = mouse;
        if (Input.GetMouseButton(1))
        {
            yaw += delta.x * mouseLookSpeed;
            pitch -= delta.y * mouseLookSpeed;
        }
        float turn = 0f;
        if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) turn -= 1f;
        if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) turn += 1f;
        yaw += turn * keyTurnSpeed * Time.deltaTime;
        float tilt = 0f;
        if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) tilt -= 1f;
        if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) tilt += 1f;
        pitch += tilt * keyTurnSpeed * 0.6f * Time.deltaTime;
        pitch = Mathf.Clamp(pitch, -60f, 75f);

        if (Input.GetKeyDown(KeyCode.R))
        {
            yaw = camT.root.eulerAngles.y;
            pitch = initialPitch;
        }

        // 左クリックで斬撃（左右交互）
        if (Input.GetMouseButtonDown(0) && slashT < 0f)
        {
            slashT = 0f;
            slashSign = -slashSign;
        }
        if (slashT >= 0f)
        {
            slashT += Time.deltaTime / slashDuration;
            if (slashT >= 1f) slashT = -1f;
        }
    }

    private void LateUpdate()
    {
        ApplyCamera();
    }

    private void FixedUpdate()
    {
        if (bladeRb == null) return;
        Vector3 pos;
        Quaternion rot;
        ComputeBladePose(out pos, out rot);
        bladeRb.MovePosition(pos);
        bladeRb.MoveRotation(rot);
    }

    private void ApplyCamera()
    {
        if (camT == null) return;
        camT.SetPositionAndRotation(basePosition + Vector3.up * eyeHeight, Quaternion.Euler(pitch, yaw, 0f));
    }

    private Vector3 AimPoint()
    {
        Vector3 mouse = Input.mousePosition;
        if (mouse.x < 0 || mouse.y < 0 || mouse.x > Screen.width || mouse.y > Screen.height)
        {
            mouse = new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f);
        }
        Vector3 point = cam.ScreenPointToRay(mouse).GetPoint(aimDistance);

        if (slashT >= 0f)
        {
            // 斜め上から斜め下へ、狙った点をなぞる弧
            float t = Mathf.SmoothStep(0f, 1f, slashT);
            float angle = Mathf.Lerp(135f, -45f, t) * Mathf.Deg2Rad;
            Vector3 right = camT.right * slashSign;
            point += (right * Mathf.Cos(angle) + camT.up * Mathf.Sin(angle)) * slashRadius;
        }
        return point;
    }

    private void ComputeBladePose(out Vector3 position, out Quaternion rotation)
    {
        Vector3 grip = camT.TransformPoint(gripOffset);
        Vector3 aim = AimPoint();

        Vector3 dir = aim - grip;
        if (dir.sqrMagnitude < 1e-4f) dir = camT.forward;
        dir.Normalize();

        // 刃の向きを振る方向に寄せる
        Vector3 swing = aim - lastAim;
        lastAim = aim;
        swing -= Vector3.Dot(swing, dir) * dir;
        if (swing.sqrMagnitude > 1e-6f) rollUp = Vector3.Slerp(rollUp, swing.normalized, 0.35f);
        else rollUp = Vector3.Slerp(rollUp, camT.right, 0.08f); // 止まっているときは刃の面を見せる
        Vector3 up = rollUp - Vector3.Dot(rollUp, dir) * dir;
        if (up.sqrMagnitude < 1e-4f) up = camT.up - Vector3.Dot(camT.up, dir) * dir;
        if (up.sqrMagnitude < 1e-4f) up = Vector3.up;

        Quaternion world = Quaternion.LookRotation(dir, up.normalized);
        Quaternion local = Quaternion.LookRotation(tipAxisLocal, edgeAxisLocal);
        rotation = world * Quaternion.Inverse(local);
        position = grip - rotation * Vector3.Scale(gripPointLocal, blade.lossyScale);
    }

    private void ApplyCursor()
    {
        Cursor.visible = true;
        Cursor.lockState = cursorFree ? CursorLockMode.None : CursorLockMode.Confined;
    }

    private void OnDisable()
    {
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private GUIStyle hudStyle;

    private void OnGUI()
    {
        if (!HudVisible) return;
        if (hudStyle == null)
        {
            hudStyle = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = Mathf.Max(14, Screen.height / 50),
                wordWrap = false
            };
            hudStyle.normal.textColor = Color.white;
        }
        string text = $"金沢ブシ デスクトップモード {DesktopModeBootstrap.Version}\n" +
                      "マウス：刀を動かす　左クリック：斬る\n" +
                      "右ドラッグ / WASD：見回す　R：視点リセット　Esc：カーソル解放　F1：説明を隠す";
        Vector2 size = hudStyle.CalcSize(new GUIContent(text));
        GUI.Box(new Rect(10, 10, size.x + 8, size.y + 4), text, hudStyle);
    }
}
