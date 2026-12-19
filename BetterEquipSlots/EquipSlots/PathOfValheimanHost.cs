using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace BetterEquipSlots.EquipSlots;

/// <summary>
/// Path of Valheiman's rings are utility items, worn in ring cells of its own equipment panel. With that panel switched off in
/// its settings they have no cells, so here they get Ring cells of their own, beside the two for other jewelry: two, and up to
/// four more as its talents unlock them. It counts
/// the stats of every item marked as worn, so wearing them here is enough for those. With its panel on, its rings are left to it.
/// </summary>
internal static class PathOfValheimanHost
{
	internal const string Guid = "treextr.pathofvalheiman";

	// The Ring cells from this one on are for its rings, the ones before it for all other rings
	internal const int FirstRing = 2;

	internal const int MostRings = 6;

	private const int BaseRings = 2;

	// How long its count must stay lower before cells are closed
	private const float CloseAfter = 10f;

	private static Func<ItemDrop.ItemData, bool> s_isRing;

	private static Func<Player, int> s_ringCount;

	private static Player s_countedFor;

	private static float s_nextCount;

	private static float s_lowerSince = -1f;

	// Until the character's talents are read, all are open: closing a cell takes its ring off
	internal static int OpenRings { get; private set; } = MostRings;

	private static Func<bool> s_panelOn;

	private static int s_checkedFrame = -1;

	private static bool s_active;

	private static bool s_errorLogged;

	private static readonly List<ItemDrop.ItemData> Worn = new List<ItemDrop.ItemData>();

	// Its setting can be changed in game, so it is asked again, once per frame
	internal static bool Active
	{
		get
		{
			if (s_panelOn == null)
			{
				return false;
			}
			if (s_checkedFrame != Time.frameCount)
			{
				s_checkedFrame = Time.frameCount;
				bool active = !s_panelOn();
				if (active != s_active)
				{
					s_active = active;
					SlotPanel.Invalidate();
				}
			}
			return s_active;
		}
	}

	internal static void Setup(Harmony harmony)
	{
		if (harmony == null || !Chainloader.PluginInfos.TryGetValue(Guid, out PluginInfo info) || info.Instance == null)
		{
			return;
		}
		Assembly assembly = info.Instance.GetType().Assembly;
		try
		{
			Type equipment = assembly.GetType("Valheiman.Api.Equipment", throwOnError: true);
			MethodInfo isRing = equipment.GetMethod("IsRing", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(ItemDrop.ItemData) }, null);
			MethodInfo panelOn = equipment.GetProperty("On", BindingFlags.Static | BindingFlags.Public)?.GetGetMethod();
			if (isRing == null || panelOn == null)
			{
				throw new MissingMethodException("its equipment API has changed");
			}
			s_isRing = (Func<ItemDrop.ItemData, bool>)Delegate.CreateDelegate(typeof(Func<ItemDrop.ItemData, bool>), isRing);
			s_panelOn = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), panelOn);
			Plugin.Log.LogInfo($"Path of Valheiman {info.Metadata.Version}: " + (Active ? "its own equipment panel is off, so its rings go in Ring slots of their own (2, up to 6 with its talents)." : "its own equipment panel is on and keeps its rings; switch that off in its settings to wear them in the slots here."));
		}
		catch (Exception ex)
		{
			s_isRing = null;
			s_panelOn = null;
			Plugin.Log.LogWarning($"Path of Valheiman {info.Metadata.Version}: its rings could not be connected to the slots: {ex.Message}");
			return;
		}
		try
		{
			MethodInfo ringCount = assembly.GetType("PassiveTree.Gear.State")?.GetMethod("RingCount", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Player) }, null);
			if (ringCount == null || ringCount.ReturnType != typeof(int))
			{
				throw new MissingMethodException("State.RingCount was not found");
			}
			s_ringCount = (Func<Player, int>)Delegate.CreateDelegate(typeof(Func<Player, int>), ringCount);
		}
		catch (Exception ex)
		{
			OpenRings = BaseRings;
			Plugin.Log.LogWarning("Path of Valheiman: the ring cells its talents unlock are not available, only the first two: " + ex.Message);
		}
		try
		{
			MethodInfo wornKey = assembly.GetType("PassiveTree.Rings")?.GetMethod("WornKey", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Player) }, null);
			if (wornKey == null || wornKey.ReturnType != typeof(string))
			{
				throw new MissingMethodException("Rings.WornKey was not found");
			}
			harmony.Patch(wornKey, postfix: new HarmonyMethod(typeof(PathOfValheimanHost), nameof(WornKeyAfter)));
		}
		catch (Exception ex)
		{
			Plugin.Log.LogWarning("Path of Valheiman: its rings are worn but not shown on the hands: " + ex.Message);
		}
	}

	// More cells open at once. Fewer only when the count stays lower: it is worked out again from the talents whenever gear or
	// talents change, and reads too low while a character loads.
	internal static void Tick()
	{
		if (s_ringCount == null || Time.unscaledTime < s_nextCount || !Active)
		{
			return;
		}
		s_nextCount = Time.unscaledTime + 0.5f;
		Player player = Player.m_localPlayer;
		if (player == null || player.m_isLoading || player.IsDead())
		{
			s_lowerSince = -1f;
			return;
		}
		if (s_countedFor != player)
		{
			s_countedFor = player;
			s_lowerSince = -1f;
			OpenRings = MostRings;
		}
		int count;
		try
		{
			count = Mathf.Clamp(s_ringCount(player), BaseRings, MostRings);
		}
		catch (Exception ex)
		{
			s_ringCount = null;
			Plugin.Log.LogWarning("Path of Valheiman could not tell how many ring cells are unlocked; they stay as they are: " + ex);
			return;
		}
		if (count >= OpenRings)
		{
			s_lowerSince = -1f;
			if (count == OpenRings)
			{
				return;
			}
		}
		else if (s_lowerSince < 0f)
		{
			s_lowerSince = Time.unscaledTime;
			return;
		}
		else if (Time.unscaledTime - s_lowerSince < CloseAfter)
		{
			return;
		}
		s_lowerSince = -1f;
		OpenRings = count;
		Plugin.Log.LogInfo($"Path of Valheiman: {count} ring slots open.");
		EquipSync.MarkDirty();
	}

	internal static bool IsRing(ItemDrop.ItemData item)
	{
		if (item?.m_shared == null || !Active)
		{
			return false;
		}
		try
		{
			return s_isRing(item);
		}
		catch (Exception ex)
		{
			if (!s_errorLogged)
			{
				s_errorLogged = true;
				Plugin.Log.LogWarning("Path of Valheiman could not tell whether an item is a ring (logged once): " + ex);
			}
			return false;
		}
	}

	internal static bool IsRingCell(SlotCell cell)
	{
		return cell.Kind == SlotKind.Ring && cell.Ordinal >= FirstRing;
	}

	// Its rings only in its cells, and other rings not in them
	internal static bool Fits(SlotCell cell, ItemDrop.ItemData item)
	{
		return cell.Kind != SlotKind.Ring || IsRingCell(cell) == IsRing(item);
	}

	// The rings it draws on the fingers (for other players too): the prefabs' hashes, comma-separated. It lists those in its own
	// cells and the game's utility item.
	private static void WornKeyAfter(Player __0, ref string __result)
	{
		if (__0 == null || !Active)
		{
			return;
		}
		Jewelry.CollectWorn(__0, Worn);
		foreach (ItemDrop.ItemData item in Worn)
		{
			if (item.m_dropPrefab != null && IsRing(item))
			{
				string hash = item.m_dropPrefab.name.GetStableHashCode().ToString();
				__result = string.IsNullOrEmpty(__result) ? hash : __result + "," + hash;
			}
		}
		Worn.Clear();
	}
}
