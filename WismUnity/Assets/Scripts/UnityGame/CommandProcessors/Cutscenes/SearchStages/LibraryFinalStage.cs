using Wism.Client.Commands.Locations;
namespace Assets.Scripts.CommandProcessors
{
    using Wism.Client.Controllers;
    public class LibraryFinalStage : LocationCutsceneStage
    {
        public LibraryFinalStage(SearchLocationCommand command)
            : base(command)
        {
        }

        protected override SceneResult ActionInternal()
        {
            var knowledge = ((SearchLibraryCommand)this.Command).Knowledge;

            Notify("{0}", string.IsNullOrEmpty(knowledge) ? "You find nothing!" : knowledge);
            if (!KeyPressed())
            {
                return SceneResult.Wait;
            }

            ClearNotifications();
            return this.Command.Result == ActionState.Succeeded
                ? SceneResult.Success
                : SceneResult.Failure;
        }
    }
}
