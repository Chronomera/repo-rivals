using System.Collections;
using System.Reflection;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace Rivals.Plugin;

// A real stock opening room. The host keeps the stock global drivers and
// Rivals binds the additional room's truck and extractor to the other crew.
internal sealed class StockRivalStartRoom : MonoBehaviour
{
    public ExtractionPoint Point { get; private set; } = null!;
    public bool Reachable { get; set; }

    internal void HideRejectedOpening()
    {
        foreach (var surface in GetComponentsInChildren<DirtFinderMapFloor>(true))
            if (StockExtractionHooks.FloorMapObject.GetValue(surface) is MapObject marker && marker)
                marker.gameObject.SetActive(false);
        gameObject.SetActive(false);
    }

    internal static IEnumerator AppendStockEntries(LevelGenerator generator, StockTruckBays bays, IEnumerator stock, bool live)
    {
        var selection = stock.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(field => field.Name.Contains("startRooms") && field.FieldType == typeof(List<PrefabRef>));
        List<PrefabRef>? pool = null;
        try
        {
            while (stock.MoveNext())
            {
                pool ??= selection.GetValue(stock) as List<PrefabRef>;
                yield return stock.Current;
            }
        }
        finally
        {
            (stock as IDisposable)?.Dispose();
        }
        if (pool is not { Count: > 0 } || bays.Starts.Count != bays.Count ||
            StockCrewEntrances.GeneratedLevelRoot(generator) is not { } parent ||
            (live && PhotonNetwork.PrefabPool is not (DefaultPool or MultiplayerPool)))
        {
            bays.Failure = "The stock opening room pool or reserved room positions were unavailable.";
            bays.CloseUnbuiltEntries(0);
            yield break;
        }

        for (var index = 0; index < bays.Count; index++)
        {
            var resource = pool[(index + 1) % pool.Count].ResourcePath;
            var position = bays.Starts[index];
            var room = live ? PhotonNetwork.InstantiateRoomObject(resource, position, Quaternion.identity) :
                LoadSolo(resource, position, parent);
            if (!room || !room.TryGetComponent<StockRivalStartRoom>(out var opening) || !opening.Point)
            {
                bays.Failure = "A reserved stock opening room could not bind its truck and first extractor.";
                bays.CloseUnbuiltEntries(index);
                yield break;
            }
            yield return null;
        }
    }

    private static GameObject? LoadSolo(string resource, Vector3 position, Transform parent)
    {
        var prefab = Resources.Load<GameObject>(resource);
        if (!prefab)
            return null;
        var staging = new GameObject("Rivals opening room staging");
        staging.SetActive(false);
        try
        {
            var room = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity, staging.transform);
            if (!Prepare(room))
                return null;
            room.transform.SetParent(parent, true);
            return room;
        }
        finally
        {
            UnityEngine.Object.Destroy(staging);
        }
    }

    internal static bool Prepare(GameObject room)
    {
        if (!room.TryGetComponent<StartRoom>(out _) || room.activeInHierarchy)
            return false;
        var screens = room.GetComponentsInChildren<TruckScreenText>(true);
        var pads = room.GetComponentsInChildren<ExtractionPoint>(true);
        if (screens.Length != 1 || pads.Length != 1 || !StockTruckSeal.ConfigureRivalDoor(screens[0]))
            return false;
        room.AddComponent<StockRivalStartRoom>().Point = pads[0];
        var truck = screens[0].transform.parent;
        foreach (var control in truck.GetComponentsInChildren<StaticGrabObject>(true))
            control.enabled = false;
        foreach (var station in truck.GetComponentsInChildren<ChargingStation>(true))
            station.enabled = false;
        foreach (var healer in truck.GetComponentsInChildren<TruckHealer>(true))
            healer.enabled = false;
        foreach (var item in room.GetComponentsInChildren<ItemVolume>(true))
            item.enabled = false;
        screens[0].enabled = false;
        return true;
    }
}
