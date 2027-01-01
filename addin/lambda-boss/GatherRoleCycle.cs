namespace LambdaBoss;

/// <summary>
///     What Alt+I, or a click on the role, turns a gathered row into (#579). The first press on a
///     formula row does what it always did (step to input, or input to step); the value comes after
///     it, then the row is back where it started. A row with no formula goes between input and value.
/// </summary>
public static class GatherRoleCycle
{
    /// <param name="first">The role the row had when the dialog first showed it.</param>
    /// <param name="current">Its role now.</param>
    /// <param name="hasFormula">Whether it can be a step (<see cref="BindingRow.CanToggleRole" />).</param>
    /// <param name="canHardcode">Whether it can be a value (<see cref="BindingRow.CanHardcode" />).</param>
    public static BindingRole Next(BindingRole first, BindingRole current, bool hasFormula, bool canHardcode)
    {
        var order = new List<BindingRole> { BindingRole.Input };
        if (hasFormula)
        {
            if (first == BindingRole.Step) order.Insert(0, BindingRole.Step);
            else order.Add(BindingRole.Step);
        }

        if (canHardcode) order.Add(BindingRole.Value);
        return order[(order.IndexOf(current) + 1) % order.Count];
    }
}
