using MelonLoader;
using UnityEngine;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;

namespace DroneCam;

/// The local player has no third-person body in SR2 (first-person only). SR2MP builds remote avatars from the
/// main-menu Beatrix model (GlobalVariables.PlayerPrefab). We clone that model, follow + animate it like the local
/// player, and only enable its renderers while the drone camera renders, so the player's own view is unaffected.
public class SelfAvatar
{
    GameObject go;
    Animator anim, src;
    SRCharacterController player;
    Renderer[] rends = Array.Empty<Renderer>();
    (int hash, AnimatorControllerParameterType type)[] ps = Array.Empty<(int, AnimatorControllerParameterType)>();
    Transform shoulder, upper, lower, hand;
    float nextTry;
    bool loggedFail;

    static GameObject Prefab() => Standalone.PlayerModel();   // Ranching Together's, or our own copy without it

    static readonly HashSet<string> Props = new() { "mesh_vacpac", "mesh_slimepedia_static", "mesh_bea_mug", "mesh_coffee_level", "quad_steam_fx", "hose_test_geo" };

    static string Path(Transform t) { var p = t.name; while (t.parent) { t = t.parent; p = t.name + "/" + p; } return p; }

    public bool Ready => go && anim && player;

    public string Debug()
    {
        if (!Ready) return "avatar: not ready (player=" + (bool)player + ")";
        var sb = new System.Text.StringBuilder();
        sb.Append($"fp renderers hidden per drone frame: {fpRends.Length}\n");
        foreach (var a in UnityEngine.Object.FindObjectsOfType<Animator>(true))
        {
            if (!a || (a.transform.position - player.transform.position).magnitude > 4) continue;
            var root = a.transform.root;
            int en = 0; foreach (var r in a.GetComponentsInChildren<Renderer>(false)) if (r.enabled) en++;
            sb.Append($"  animator {a.name} root={root.name} path={Path(a.transform)} pos={a.transform.position} enabledRends={en} active={a.gameObject.activeInHierarchy}\n");
        }
        sb.Append($"avatar go={go.transform.position} active={go.activeInHierarchy} scale={go.transform.lossyScale} player={player.transform.position} rends={rends.Length}\n");
        int i = 0;
        foreach (var r in rends) { if (!r || !r.gameObject.activeInHierarchy) continue; i++; sb.Append($"  {r.name} {r.GetIl2CppType().Name} active={r.gameObject.activeInHierarchy} en={r.enabled} layer={r.gameObject.layer} bounds={r.bounds.center}/{r.bounds.size}\n"); }
        return sb.ToString();
    }

    public void Tick(Camera viewCam)
    {
        if (!Ready)
        {
            if (Time.unscaledTime < nextTry) return;
            nextTry = Time.unscaledTime + 2f;
            try { Build(); }
            catch (Exception e) { if (!loggedFail) { loggedFail = true; MelonLogger.Warning("selfavatar: " + e.Message); } }
            if (!Ready) return;
        }
        foreach (var r in rends) if (r && r.enabled) r.enabled = false; // never visible outside the drone render
        var pt = player.transform;
        go.transform.SetPositionAndRotation(pt.position, Quaternion.Euler(0, pt.eulerAngles.y, 0));
        if (src)
            foreach (var (h, ty) in ps)
            {
                if (ty == AnimatorControllerParameterType.Float) anim.SetFloat(h, src.GetFloat(h));
                else if (ty == AnimatorControllerParameterType.Int) anim.SetInteger(h, src.GetInteger(h));
                else if (ty == AnimatorControllerParameterType.Bool) anim.SetBool(h, src.GetBool(h));
            }
    }

    /// Runs after animation (LateUpdate / end of frame): hold the vac arm up and aim it with the look pitch, like SR2MP.
    void PoseArm(float lookPitch)
    {
        if (!shoulder) return;
        shoulder.localRotation = Quaternion.Euler(320, 180, -lookPitch + 89);
        hand.localRotation = Quaternion.Euler(90, 180, 0);
        shoulder.localPosition = new Vector3(-0.0612f, -0.1155f, 0.2556f);
        upper.localRotation = Quaternion.identity;
        lower.localRotation = Quaternion.Euler(0, 6, 0);
    }

    // first-person view model (vac in hand) hangs off the player camera; hide it from the drone
    readonly List<Renderer> fpHidden = new();
    Renderer[] fpRends = Array.Empty<Renderer>();
    float nextFpScan;

    public void BeginRender(Camera mainCam)
    {
        if (!Ready) return;
        if (mainCam && Time.unscaledTime >= nextFpScan)
        {
            nextFpScan = Time.unscaledTime + 2f;
            // first-person vac on the camera + the game's partial third-person body (legs, hip vac, shadow proxies)
            var l = new List<Renderer>(mainCam.GetComponentsInChildren<Renderer>(false));
            l.AddRange(player.GetComponentsInChildren<Renderer>(false));
            fpRends = l.ToArray();
        }
        fpHidden.Clear();
        foreach (var r in fpRends) if (r && r.enabled) { r.enabled = false; fpHidden.Add(r); }
        float pitch = mainCam ? mainCam.transform.eulerAngles.x : 0;
        if (pitch > 180) pitch -= 360;
        PoseArm(pitch);
        foreach (var r in rends) if (r) r.enabled = true;
    }

    public void EndRender()
    {
        foreach (var r in fpHidden) if (r) r.enabled = true;
        fpHidden.Clear();
        foreach (var r in rends) if (r) r.enabled = false;
    }

    void Build()
    {
        player = UnityEngine.Object.FindObjectOfType<SRCharacterController>();
        if (!player) return;
        var prefab = Prefab();
        if (!prefab) { if (!loggedFail) { loggedFail = true; MelonLogger.Warning("selfavatar: no player body yet (made at the main menu)"); } return; }
        Animator modelAnim = null;
        for (int i = 0; i < prefab.transform.childCount; i++)
        {
            var a = prefab.transform.GetChild(i).GetComponentInChildren<Animator>(true);
            if (a) { modelAnim = a; break; }
        }
        if (!modelAnim) { MelonLogger.Warning("selfavatar: prefab has no animator"); return; }
        Destroy();
        foreach (var t in UnityEngine.Object.FindObjectsOfType<Transform>(true))   // leftovers from earlier builds
            if (t && t.name == "DroneCamSelfAvatar" && !t.parent) UnityEngine.Object.Destroy(t.gameObject);
        go = new GameObject("DroneCamSelfAvatar");
        go.SetActive(false); // strip components before anything on the clone can Awake
        go.transform.localScale = Vector3.one * prefab.transform.localScale.x;
        var model = UnityEngine.Object.Instantiate(modelAnim.gameObject, go.transform, false);
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        // visual only: no physics, no scripts other than the Animator (colliders here shove the real player around)
        foreach (var c in model.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(c);
        foreach (var rb in model.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(rb);
        foreach (var mb in model.GetComponentsInChildren<MonoBehaviour>(true)) UnityEngine.Object.DestroyImmediate(mb);
        SetLayer(model.transform, 2); // IgnoreRaycast
        model.SetActive(true);
        go.SetActive(true);
        anim = model.GetComponent<Animator>();
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        src = player.GetComponent<Animator>();
        if (src && src.runtimeAnimatorController)
        {
            anim.runtimeAnimatorController = UnityEngine.Object.Instantiate(src.runtimeAnimatorController);
            anim.avatar = src.avatar;
            var list = new List<(int, AnimatorControllerParameterType)>();
            foreach (var p in src.parameters) list.Add((p.nameHash, p.type));
            ps = list.ToArray();
        }
        shoulder = anim.GetBoneTransform(HumanBodyBones.RightShoulder);
        upper = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
        lower = anim.GetBoneTransform(HumanBodyBones.RightLowerArm);
        hand = anim.GetBoneTransform(HumanBodyBones.RightHand);
        var rl = new List<Renderer>();
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            if (Props.Contains(r.name)) { r.gameObject.SetActive(false); continue; }  // main-menu props (spare vac, mug, slimepedia)
            if (r.TryCast<SkinnedMeshRenderer>() is { } s) s.updateWhenOffscreen = true;
            r.enabled = false;
            rl.Add(r);
        }
        rends = rl.ToArray();
        MelonLogger.Msg($"selfavatar built (no physics): {rends.Length} renderers, {ps.Length} anim params, arm={(shoulder ? "yes" : "no")}");
    }

    static void SetLayer(Transform t, int l) { t.gameObject.layer = l; for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), l); }

    public void Destroy()
    {
        if (go) UnityEngine.Object.Destroy(go);
        go = null; anim = null; rends = Array.Empty<Renderer>();
    }
}
