using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using Mirror;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ItemPack.Items;

/// <summary>
/// Kamehameha (Dragon Ball): hold left click to gather energy, release to fire a beam where you're aiming.
/// The longer the charge (up to 3 seconds), the wider the beam and the harder it blasts golf balls.
/// Everyone it hits is vaporized like by the railgun and sent back to their spawn. The beam stops at walls and terrain.
/// </summary>
internal class KamehamehaItem : CustomItem
{
    public static KamehamehaItem Instance { get; private set; }

    public override int Id => 105;
    public override string Key => "Kamehameha";
    public override string DisplayName => "Kamehameha";
    // Mid-range beam.
    public override PoolWeights BoxWeights => new(close: 4, medium: 5, far: 2, veryFar: 0, aheadOfBall: 0, drivingRange: 20);
    // The flash camera is held with both hands in front of the chest: close enough to cupped hands.
    public override ItemType TemplateItem => ItemType.FlashCamera;
    public override EquipmentType TemplateEquipment => EquipmentType.FlashCamera;
    public override string AssetName => "kamehameha";
    public override bool HandlesOwnInput => true;
    // Holding right click aims like the dueling pistol (crosshair, slower walk, closer camera), also while charging.
    public override ReticleType AimReticle => ReticleType.DuelingPistol;
    public override bool AimWhileUsing => true;
    protected override bool HasMesh => false;

    protected override int DefaultUses => 1;

    internal static ConfigEntry<float> MaxChargeSeconds;
    internal static ConfigEntry<float> MaxRange;
    internal static ConfigEntry<float> MinRadius;
    internal static ConfigEntry<float> MaxRadius;
    internal static ConfigEntry<float> MinLaunch;
    internal static ConfigEntry<float> MaxLaunch;
    internal static ConfigEntry<float> SoundVolume;

    internal static ConfigEntry<bool> DestroyCarts;
    internal static ConfigEntry<bool> Levitate;
    internal static ConfigEntry<float> LevitateSpeed;
    internal static ConfigEntry<float> HoverHeight;

    private static bool charging;
    private static float chargeStart;
    private static readonly Collider[] overlap = new Collider[128];

    /// <summary>Whether the local player is channeling (holding the charge), which lifts them off the ground.</summary>
    internal static bool Charging => charging;

    public KamehamehaItem() => Instance = this;

    protected override void BindConfig()
    {
        MaxChargeSeconds = Bind("MaxChargeSeconds", 3f, "Seconds to reach full power.");
        MaxRange = Bind("MaxRange", 600f, "Beam length (meters); walls and terrain stop it sooner.");
        MinRadius = Bind("MinRadius", 0.6f, "Beam radius with no charge (meters).");
        MaxRadius = Bind("MaxRadius", 2.2f, "Beam radius at full charge (meters).");
        MinLaunch = Bind("MinLaunch", 14f, "Launch speed for golf balls hit with no charge.");
        MaxLaunch = Bind("MaxLaunch", 40f, "Launch speed for golf balls hit at full charge.");
        SoundVolume = Bind("SoundVolume", 1f, "Volume of the charge and blast (0-1). Local setting.");
        DestroyCarts = Bind("DestroyCarts", true, "Whether the beam destroys golf carts (and eliminates their riders). Host setting.");
        Levitate = Bind("Levitate", true, "Whether you float while channeling: walking moves you the way you're looking (up and down too).");
        LevitateSpeed = Bind("LevitateSpeed", 4f, "How fast you move while levitating (m/s).");
        HoverHeight = Bind("HoverHeight", 1.3f, "How far above the ground you float while channeling (meters).");
    }

    // No model in hand: the energy is the weapon.
    public override GameObject CreateHeldModel(Transform parent, float scale)
    {
        var empty = new GameObject("KamehamehaHands");
        empty.transform.SetParent(parent, false);
        return empty;
    }

    // Dropped, it's a glowing ball of energy (there's nothing to hold).
    public override GameObject CreateDroppedModel(Transform parent)
    {
        GameObject orb = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(orb.GetComponent<Collider>());
        orb.name = "KamehamehaOrb";
        orb.transform.SetParent(parent, false);
        orb.transform.localScale = Vector3.one * 0.35f;
        orb.GetComponent<MeshRenderer>().sharedMaterial = UnlitMaterials.Opaque(null, new Color(0.45f, 0.75f, 1f) * 1.4f);
        var light = orb.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = new Color(0.4f, 0.65f, 1f);
        light.range = 3f;
        light.intensity = 2f;
        return orb;
    }

    // Charging and firing come from Tick (hold and release left click).
    public override IEnumerator UseRoutine(PlayerInventory inventory, bool aiming)
    {
        yield break;
    }

    protected override void RegisterMessages() => KameNet.InitSerializers();
    public override void OnStartServer() => KameNet.RegisterServerHandlers();
    public override void OnStopServer() => KameNet.ResetServer();
    public override void OnStartClient() => KameNet.RegisterClientHandlers();
    public override void OnStopClient() => KameEffects.ClearAll();

    public override void Tick()
    {
        KameEffects.Tick();
        bool holding = OwnInput.TryGetHolder<KamehamehaItem>(out PlayerInventory inventory);        if (charging && (!holding || inventory.PlayerInfo.Movement.IsKnockedOutOrRecovering))
        {
            CancelCharge(inventory);
            return;
        }
        if (!holding || Mouse.current == null)
        {
            return;
        }
        if (!charging && Mouse.current.leftButton.wasPressedThisFrame && OwnInput.CanUse(inventory))
        {
            charging = true;
            ItemUse.BreakStealth(inventory);
            chargeStart = Time.time;
            inventory.SetCurrentItemUse(ItemUseType.Regular); // hands up
            KameEffects.SetCharging(inventory.PlayerInfo.netId, true);
            KameNet.SendCharging(true);
        }
        else if (charging && (!Mouse.current.leftButton.isPressed || Time.time - chargeStart > MaxChargeSeconds.Value + AutoFireSeconds))
        {
            charging = false;
            Fire(inventory, Mathf.Clamp01((Time.time - chargeStart) / MaxChargeSeconds.Value));
        }
        else if (charging)
        {
            // Once at full power the beam fires by itself after a few more seconds: the wheel counts that down.
            float heldFull = Time.time - chargeStart - MaxChargeSeconds.Value;
            if (heldFull >= 0f)
            {
                TimerWheel.Show(1f - heldFull / AutoFireSeconds);
            }
        }
    }

    /// <summary>Seconds a fully charged beam is held before it fires on its own.</summary>
    private const float AutoFireSeconds = 4f;

    private static void CancelCharge(PlayerInventory inventory)
    {
        charging = false;
        if (GameManager.LocalPlayerInfo != null)
        {
            KameEffects.SetCharging(GameManager.LocalPlayerInfo.netId, false);
        }
        KameNet.SendCharging(false);
        if (inventory != null)
        {
            inventory.SetCurrentItemUse(ItemUseType.None);
        }
    }

    private static void Fire(PlayerInventory inventory, float charge)
    {
        PlayerInfo player = inventory.PlayerInfo;
        player.Movement.AlignWithCameraImmediately();
        Vector3 origin = KameEffects.HandsPosition(player);
        Camera cam = GameManager.Camera;
        Vector3 aim = cam.transform.position + cam.transform.forward * MaxRange.Value;
        if (Physics.Raycast(cam.transform.position, cam.transform.forward, out RaycastHit aimHit, MaxRange.Value + 20f, SolidMask, QueryTriggerInteraction.Ignore)
            && Vector3.Dot(aimHit.point - origin, cam.transform.forward) > 1f)
        {
            aim = aimHit.point;
        }
        Vector3 direction = (aim - origin).normalized;
        // The beam goes on through portals, so it's a few straight pieces; length is the whole path.
        List<PortalPaths.Segment> path = PortalPaths.Trace(origin, direction, MaxRange.Value, SolidMask, out float length);
        float radius = Mathf.Lerp(MinRadius.Value, MaxRadius.Value, charge);
        float power = Mathf.Lerp(MinLaunch.Value, MaxLaunch.Value, charge);

        // Everyone in the beam (except us) gets hit like by the railgun: vaporized and sent back to their spawn.
        // The beam can go through portals, so each straight piece is checked, with the distance counted along the whole path.
        var victims = new List<(Hittable hittable, Vector3 point, Vector3 direction, Vector3 origin, float distance)>();
        var seen = new HashSet<uint>();
        float travelled = 0f;
        foreach (PortalPaths.Segment segment in path)
        {
            // Everyone inside the beam's tube is hit, however many are lined up behind each other (it goes through people).
            int count = Physics.OverlapCapsuleNonAlloc(segment.origin, segment.End, radius, overlap, GameManager.LayerSettings.PlayersMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                PlayerInfo target = overlap[i].GetComponentInParent<PlayerInfo>();
                if (target != null && target != player && seen.Add(target.netId))
                {
                    float along = Mathf.Clamp(Vector3.Dot(target.transform.position - segment.origin, segment.direction), 0f, segment.length);
                    victims.Add((target.AsHittable, target.transform.position + Vector3.up, segment.direction, segment.origin, travelled + along));
                }
            }
            travelled += segment.length;
        }

        ItemUse.BreakStealth(inventory);
        Plugin.Log.LogInfo($"Kamehameha fired: {victims.Count} player(s) in the beam, {length:0} m long.");
        ulong useHash = inventory.GetEquippedItemUseHash();
        inventory.DecrementUseFromSlotAt(inventory.EquippedItemIndex);
        foreach ((Hittable hittable, Vector3 point, Vector3 hitDirection, Vector3 hitOrigin, float distance) in victims)
        {
            // Each victim gets its own use id, like each player a sniper round goes through.
            hittable.HitWithItem(ItemType.Railgun, inventory.IncrementAndGetCurrentItemUseId(ItemType.Railgun), hittable.transform.InverseTransformPoint(point), hitDirection,
                hittable.transform.InverseTransformPoint(hitOrigin), distance, inventory, projectileReflectionData: ProjectileReflectionData.NotReflected, isInSpecialState: false,
                canHitWithNoUser: false, hitTimestamp: NetworkTime.time, itemUseHash: useHash);
        }
        inventory.CmdValidateAndConsumeItemUse(useHash); // after the hits, like the guns
        KameEffects.Fire(player.netId, origin, direction, length, radius);
        KameNet.SendFire(origin, direction, length, radius, power);
        inventory.StartCoroutine(FinishAfter(inventory, 0.8f));
    }

    private static IEnumerator FinishAfter(PlayerInventory inventory, float seconds)
    {
        yield return new WaitForSeconds(seconds);
        ItemUse.Finish(inventory);
    }

    /// <summary>World geometry that stops the beam (not players, balls or items).</summary>
    private static int SolidMask => WorldMask.Solid;
}
