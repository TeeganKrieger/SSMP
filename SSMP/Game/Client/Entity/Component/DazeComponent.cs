// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// The stars and the ringing of a stunned boss are an object that its "Stun Control" FSM spawns once. The players who
/// are there get that from the replayed action; one who enters while the boss lies stunned gets it from here.
internal class DazeComponent : EntityComponent {
    private const string FsmName = "Stun Control";
    private const string Variable = "DazedEffect";

    private readonly PlayMakerFSM _hostFsm;
    private readonly PlayMakerFSM _clientFsm;

    /// <summary>Scene host: what was sent last.</summary>
    private bool _sent;

    /// <summary>Scene client: the effect that was spawned here, not by the replayed action.</summary>
    private GameObject? _spawned;

    private DazeComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        PlayMakerFSM hostFsm,
        PlayMakerFSM clientFsm
    ) : base(netClient, entityId, gameObject) {
        _hostFsm = hostFsm;
        _clientFsm = clientFsm;
    }

    /// <returns>The component, or null for an enemy that cannot be dazed.</returns>
    public static DazeComponent? TryCreate(NetClient netClient, ushort entityId, HostClientPair<GameObject> objects) {
        var host = Find(objects.Host);
        var client = Find(objects.Client);
        return host == null || client == null
            ? null
            : new DazeComponent(netClient, entityId, objects, host, client);
    }

    private static PlayMakerFSM? Find(GameObject owner) =>
        owner.GetComponents<PlayMakerFSM>().FirstOrDefault(
            fsm => fsm.FsmName == FsmName && fsm.FsmVariables.FindFsmGameObject(Variable) != null
        );

    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled || _hostFsm == null) return;

        var effect = _hostFsm.FsmVariables.FindFsmGameObject(Variable)?.Value;
        var dazed = effect != null && effect.activeInHierarchy;
        if (dazed == _sent) return;

        _sent = dazed;
        var data = new EntityNetworkData {
            Type = EntityComponentType.Daze
        };
        data.Packet.Write(dazed);
        SendData(data);
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        if (!IsControlled) return;

        var dazed = data.Packet.ReadBool();
        _sent = dazed;
        if (!dazed) {
            End();
        } else if (alreadyInSceneUpdate && _spawned == null) {
            Show();
        }
    }

    private void Show() {
        var copy = GameObject.Client;
        if (copy == null || _clientFsm == null) return;

        EntityInitializer.CheckPreProcessFsm(_clientFsm);
        var prefab = _clientFsm.FsmStates.SelectMany(state => state.Actions).OfType<SpawnObjectFromGlobalPool>()
            .Select(spawn => spawn.gameObject?.Value).FirstOrDefault(value => value != null);
        var marker = copy.GetComponentsInChildren<Transform>(true)
            .FirstOrDefault(child => child.name == "DazedEffect Marker");
        if (prefab == null || marker == null) return;

        _spawned = prefab.Spawn(marker.position, Quaternion.identity);
        var scale = marker.localScale;
        _spawned.transform.localScale = new Vector3(scale.x, scale.y, _spawned.transform.localScale.z);
        _spawned.transform.SetParent(copy.transform, true);
        if (_spawned.TryGetComponent<tk2dSpriteAnimator>(out var animator)) animator.Play("Dazed");
        // The replayed actions that end the daze look for it here
        _clientFsm.FsmVariables.FindFsmGameObject(Variable).Value = _spawned;
        TestEventLog.Log("daze_shown", ("ssmpId", EntityId), ("object", copy.name), ("effect", prefab.name));
    }

    private void End() {
        if (_spawned == null) return;

        var effect = _spawned;
        _spawned = null;
        foreach (var source in effect.GetComponentsInChildren<AudioSource>(true)) {
            source.Stop();
        }

        MonoBehaviourUtil.Instance.StartCoroutine(Recycle(effect));
    }

    private static IEnumerator Recycle(GameObject effect) {
        // Its end animation
        yield return new WaitForSeconds(1f);
        if (effect != null && effect.activeSelf) effect.Recycle();
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
        End();
    }

    /// <inheritdoc />
    public override void Destroy() {
        End();
    }
}
