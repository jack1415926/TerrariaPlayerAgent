using Terraria;

namespace TerrariaPlayerAgent.Common;

// Grants are deliberately scoped to a controller, actor generation and live chest object.
internal sealed class SharedChest(WorldChest target, int type, int count)
{
    internal WorldChest Target => target;
    internal string? DepositName { get; init; }
    internal int Type => type;
    internal int Remaining { get; private set; } = count;
    internal bool Active { get; private set; } = true;
    internal bool Allows(int item, int amount) => Active && DepositName == null && item == Type && amount > 0 && amount <= Remaining &&
        WorldChest.Read(Target.Tile) == Target;
    internal void Spend(int amount) => Remaining -= amount;
    internal void Revoke() => Active = false;
}
