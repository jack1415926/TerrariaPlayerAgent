using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Terraria;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal sealed partial class MagicNetwork
{
    // 0.7.0.11 uses a byref-like AccessContext. Reflection cannot box it.
    // Bind exactly "using (CreateAccessContext(actor)) HandleCraftWithdrawAndDeposit(...)"
    // without making either the assembly or its types a load-time dependency.
    private delegate List<Item> NativeCommit(int actorId, ModTileEntity core, List<Item> debit, List<Item> credit);
    private NativeCommit? commit;

    private NativeCommit BindCommit()
    {
        var enter = securitySystem.GetMethod("CreateAccessContext", [typeof(int)])!;
        var dispose = enter.ReturnType.GetMethod("Dispose", Type.EmptyTypes)!;
        var handle = heart.Mod.Code.GetType("MagicStorage.CraftingGUI", true)!
            .GetMethod("HandleCraftWithdrawAndDeposit", BindingFlags.Static | BindingFlags.NonPublic)!;
        var method = new DynamicMethod("CommitStorageRecipe", typeof(List<Item>),
            [typeof(int), typeof(ModTileEntity), typeof(List<Item>), typeof(List<Item>)], handle.Module);
        var il = method.GetILGenerator();
        var context = il.DeclareLocal(enter.ReturnType);
        var result = il.DeclareLocal(typeof(List<Item>));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, enter);
        il.Emit(OpCodes.Stloc, context);
        il.BeginExceptionBlock();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Castclass, heart.GetType());
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Call, handle);
        il.Emit(OpCodes.Stloc, result);
        il.BeginFinallyBlock();
        il.Emit(OpCodes.Ldloca, context);
        il.Emit(OpCodes.Call, dispose);
        il.EndExceptionBlock();
        il.Emit(OpCodes.Ldloc, result);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<NativeCommit>();
    }

    internal Item[] Ingredients(IReadOnlyDictionary<int, int> allocation)
    {
        var remaining = new Dictionary<int, int>(allocation);
        var list = new List<Item>();
        foreach (var item in Available(Read(out _).Where(i => allocation.ContainsKey(i.type)).ToArray()))
        {
            int n = Math.Min(item.stack, remaining[item.type]);
            if (n <= 0) continue;
            list.Add(Portion(item, n));
            remaining[item.type] -= n;
            if (list.Count > 100) throw new InvalidOperationException("本次网络材料堆过多");
        }
        return list.ToArray();
    }

    internal string? Commit(Item[] inputs, int[] balance, Func<bool> owns)
    {
        var debit = new List<Item>();
        for (int s = WorldChest.InventorySlots; s < inputs.Length; s++)
            if (inputs[s].stack > balance[s]) debit.Add(Portion(inputs[s], inputs[s].stack - balance[s]));
        if (debit.Count == 0) return Authorized(owns) ? null : "网络访问失效";
        commit ??= BindCommit();
        var stock = Read(out _);
        var changes = debit.GroupBy(i => (i.type, i.prefix))
            .Select(g => (Key: g.First().Clone(), Amount: g.Sum(i => (long)i.stack), Before: Total(stock, g.First()))).ToArray();
        foreach (var c in changes)
            if (c.Before < c.Amount || stock.Any(i => i.type == c.Key.type && i.prefix == c.Key.prefix &&
                (!WorldChest.Available(i) || !WorldChest.SameSavedData(i, c.Key)))) return "网络材料变化或受保护";
        if (!Authorized(owns)) return "网络授权已变化";

        // Results are already staged for the AI by RegisteredRecipes. Keep the
        // network credit separate so old identical equipment cannot become our receipt.
        Exception? failure = null;
        List<Item> excess = [];
        try { excess = commit(actor.whoAmI, heart, debit, []); }
        catch (Exception ex) { failure = ex; }
        var after = Items();
        bool confirmed = excess.Count == 0;
        foreach (var c in changes)
        {
            long actual = c.Before - Total(after, c.Key);
            Record("craft", c.Key, c.Amount, actual, failure != null || actual != c.Amount);
            confirmed &= actual == c.Amount;
            Refresh(c.Key.type);
        }
        if (!confirmed)
        {
            // An interrupted debit has no output. Reconcile the actual deficit
            // once, never the requested total. A normal native rollback already
            // restored its items, except for the explicit excess it returned.
            foreach (var c in changes)
            {
                long missing = c.Before - Total(after, c.Key);
                if (missing <= 0 || missing > c.Amount) continue;
                var returned = excess.Where(i => i.type == c.Key.type && i.prefix == c.Key.prefix).ToArray();
                if (failure == null && returned.Sum(i => (long)i.stack) != missing) continue;
                foreach (Item input in failure == null ? returned : inputs.Skip(WorldChest.InventorySlots)
                    .Where(i => i.type == c.Key.type && i.prefix == c.Key.prefix))
                {
                    if (missing == 0) break;
                    int n = (int)Math.Min(missing, input.stack);
                    Item remainder = Portion(input, n);
                    int free = Array.FindIndex(actor.inventory, 0, WorldChest.InventorySlots, i => i.IsAir);
                    if (free >= 0) actor.inventory[free] = remainder;
                    else if (Authorized(owns))
                    {
                        long before = Total(Items(), remainder);
                        heart.GetType().GetMethod("TryDeposit", [typeof(Item), typeof(Player)])!.Invoke(heart, [remainder, actor]);
                        if (!remainder.IsAir || Total(Items(), input) - before != n)
                            throw new InvalidOperationException("未确认材料退回，请核对网络及背包");
                        Refresh(input.type);
                    }
                    else throw new InvalidOperationException("退料空间或授权失效，请核对库存");
                    Record("return", input, n, n, true);
                    missing -= n;
                }
            }
            throw new InvalidOperationException("原生制作事务未确认，禁止重放", failure);
        }
        // A lost reply after a complete measured debit still settles the staged
        // output once. Never repeat the native write.
        if (failure != null) heart.Mod.Logger.Warn("[TPA] Confirmed storage debit after interrupted return", failure);
        return null;
    }
}
