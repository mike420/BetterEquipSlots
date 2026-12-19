using System;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace BetterEquipSlots.EquipSlots;

/// <summary>
/// Computer Accessories' necklaces, rings and earrings can only be worn in slots it adds to AzuExtendedPlayerInventory. Here its
/// five slots are the Amulet, Ring and Earring cells: its questions about where its slots are get answered with those cells, and
/// its own code does the rest (bonuses, keeping them on death, wearing the next tier crafted from a worn piece).
/// </summary>
internal static class ComputerAccessoriesHost
{
	internal const string Guid = "com.computer.accessories";

	private const string PrefabPrefix = "Computer_Accessories_Wood";

	private const int Tiers = 9;

	// In the order of its own slots: necklace, ring left, ring right, earring left, earring right
	private static readonly SlotCell[] Cells =
	{
		Cell(SlotKind.Amulet, 0),
		Cell(SlotKind.Ring, 0),
		Cell(SlotKind.Ring, 1),
		Cell(SlotKind.Earring, 0),
		Cell(SlotKind.Earring, 1)
	};

	private static SlotCell Cell(SlotKind kind, int ordinal)
	{
		return SlotLayout.Equipment.Find(cell => cell.Kind == kind && cell.Ordinal == ordinal);
	}

	internal static void Setup(Harmony harmony)
	{
		if (harmony == null || !Chainloader.PluginInfos.TryGetValue(Guid, out PluginInfo info) || info.Instance == null)
		{
			return;
		}
		try
		{
			Assembly assembly = info.Instance.GetType().Assembly;
			Type slots = assembly.GetType("Computer.Accessories.AzuSlots", throwOnError: true);
			Type equipment = assembly.GetType("Computer.Accessories.Equipment", throwOnError: true);

			// All of them are found before any is patched, so a version that changed them is left as it is
			MethodInfo ready = Find(slots, "get_Ready", typeof(bool));
			MethodInfo register = Find(slots, "Register", typeof(void));
			MethodInfo position = Find(slots, "TryPosition", typeof(bool), typeof(Inventory), typeof(int), typeof(Vector2i).MakeByRefType());
			MethodInfo bound = Find(equipment, "Bound", typeof(int), typeof(ItemDrop.ItemData));
			MethodInfo commit = Find(equipment, "Commit", typeof(bool), typeof(Player), typeof(ItemDrop.ItemData), typeof(int));

			harmony.Patch(ready, prefix: Patch(nameof(ReadyBefore)));
			harmony.Patch(register, prefix: Patch(nameof(RegisterBefore)));
			harmony.Patch(position, prefix: Patch(nameof(TryPositionBefore)));
			harmony.Patch(bound, postfix: Patch(nameof(BoundAfter)));
			harmony.Patch(commit, prefix: Patch(nameof(CommitBefore)));

			RegisterItems("Necklace", SlotKind.Amulet);
			RegisterItems("Ring", SlotKind.Ring);
			RegisterItems("Earring", SlotKind.Earring);
			Plugin.Log.LogInfo($"Computer Accessories {info.Metadata.Version}: its necklaces, rings and earrings go in the Amulet, Ring and Earring slots.");
		}
		catch (Exception ex)
		{
			Plugin.Log.LogWarning($"Computer Accessories {info.Metadata.Version} could not be connected to the slots: {ex.Message}");
		}
	}

	private static MethodInfo Find(Type type, string name, Type result, params Type[] args)
	{
		MethodInfo method = type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, args, null);
		if (method == null || method.ReturnType != result)
		{
			throw new MissingMethodException(type.Name + "." + name + " was not found");
		}
		return method;
	}

	private static HarmonyMethod Patch(string name)
	{
		return new HarmonyMethod(typeof(ComputerAccessoriesHost), name);
	}

	private static void RegisterItems(string name, SlotKind kind)
	{
		// Without a tier: the old items, which it converts or removes on load
		Jewelry.Register(PrefabPrefix + name, kind);
		for (int tier = 1; tier <= Tiers; tier++)
		{
			Jewelry.Register(PrefabPrefix + name + "_T" + tier, kind);
		}
	}

	private static int SlotAt(Vector2i pos)
	{
		return Array.FindIndex(Cells, cell => cell.Pos == pos);
	}

	private static bool ReadyBefore(ref bool __result)
	{
		__result = true;
		return false;
	}

	// It would only look for Azu, and log that there are no slots
	private static bool RegisterBefore()
	{
		return false;
	}

	// __0 the inventory, __1 its slot, __2 (out) the slot's cell
	private static bool TryPositionBefore(Inventory __0, int __1, ref Vector2i __2, ref bool __result)
	{
		__result = __1 >= 0 && __1 < Cells.Length && SlotInventory.IsSlotInventory(__0);
		__2 = __result ? Cells[__1].Pos : new Vector2i(-1, -1);
		return false;
	}

	// It gives a bonus only when the slot it saved on the item is the one the item is in. Dragging a ring to the other Ring cell
	// does not go through it, so for an item in a cell the cell decides.
	private static void BoundAfter(ItemDrop.ItemData __0, ref int __result)
	{
		int slot = SlotAt(__0.m_gridPos);
		if (slot >= 0)
		{
			__result = slot;
		}
	}

	// It wears an item (__1) in a slot (__2) and leaves moving it there to Azu
	private static bool CommitBefore(Player __0, ItemDrop.ItemData __1, ref int __2, ref bool __result)
	{
		Inventory inventory = __0 != null ? ((Humanoid)__0).m_inventory : null;
		if (__1 == null || !SlotInventory.IsSlotInventory(inventory) || !inventory.ContainsItem(__1))
		{
			return true;
		}
		if (!SlotInventory.InOwnCell(__1) && !Place(inventory, __1, __2))
		{
			__result = false;
			return false;
		}
		int slot = SlotAt(__1.m_gridPos);
		if (slot >= 0)
		{
			__2 = slot;
		}
		return true;
	}

	private static bool Place(Inventory inventory, ItemDrop.ItemData item, int slot)
	{
		if (slot >= 0 && slot < Cells.Length && SlotLayout.Accepts(Cells[slot], item) && SlotInventory.ItemIn(inventory, Cells[slot]) == null)
		{
			item.m_gridPos = Cells[slot].Pos;
			return true;
		}
		using (EquipSync.BusyScope.Enter())
		{
			return EquipSync.PlaceIntoSlot(inventory, item, SlotLayout.HomeKind(item));
		}
	}
}
