using System;
using Wism.Client.Core.Boons;
using Wism.Client.MapObjects;

namespace Wism.Client.Agent.CommandProcessors.SearchProcessors.BoonIdentifiers;

public class AlliesBoonIdentifier : IBoonIdentifier
{
    private readonly Action<string> display;

    public AlliesBoonIdentifier() : this(null)
    {
    }

    internal AlliesBoonIdentifier(Action<string> display)
    {
        this.display = display ?? (message => Notify.DisplayAndWait(message));
    }

    public bool CanIdentify(IBoon boon)
    {
        return boon is AlliesBoon;
    }

    public void Identify(IBoon boon)
    {
        if (!CanIdentify(boon))
        {
            throw new ArgumentException("Cannot identify " + boon);
        }

        if (boon.Result is not Army[] { Length: > 0 } armies || armies[0] == null)
            throw new InvalidOperationException("The allies boon did not contain a redeemed army.");

        var name = armies[0].DisplayName;
        display(armies.Length == 1
            ? $"An ally has offered to join your party ({name})!"
            : $"{armies.Length} allies have offered to join your party ({name})!");
    }
}