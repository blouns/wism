using System;
using Wism.Client.Core.Boons;

namespace Wism.Client.Agent.CommandProcessors.SearchProcessors.BoonIdentifiers;

public class ThroneBoonIdentifier : IBoonIdentifier
{
    private readonly Action<string> displayResult;

    public ThroneBoonIdentifier(Action<string> displayResult = null)
    {
        this.displayResult = displayResult ?? (message => Notify.DisplayAndWait(message));
    }

    public bool CanIdentify(IBoon boon)
    {
        return boon is ThroneBoon;
    }

    public void Identify(IBoon boon)
    {
        if (!CanIdentify(boon))
        {
            throw new ArgumentException("Cannot identify " + boon);
        }

        var strengthBoon = (int)boon.Result;
        if (strengthBoon == 0)
        {
            displayResult("The gods ignore you!");
        }
        else if (strengthBoon > 0)
        {
            displayResult($"Your strength has increased by {strengthBoon}!");
        }
        else
        {
            displayResult($"Your strength decreased by {strengthBoon}");
        }
    }
}