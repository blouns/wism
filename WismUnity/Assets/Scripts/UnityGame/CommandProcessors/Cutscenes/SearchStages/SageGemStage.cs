using Wism.Client.Commands.Locations;

namespace Assets.Scripts.CommandProcessors
{
    public class SageGemStage : LocationCutsceneStage
    {
        public SageGemStage(SearchLocationCommand command)
            : base(command)
        {
        }

        protected override SceneResult ActionInternal()
        {
            if (((SearchSageCommand)this.Command).Gold > 0)
            {
                Notify("The seer gives you a gem...  [Space]");
                return ContinueOnKeyPress();
            }
            else
            {
                return SceneResult.Continue;
            }
        }
    }
}
