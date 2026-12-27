using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Assets.Scripts.UI
{
    // The number button and the editable name are separate hit targets.
    // A field losing focus must never claim the next selection.
    public sealed class SaveSlotFocus : MonoBehaviour, ISelectHandler, IPointerClickHandler
    {
        private SaveLoadPicker picker;
        private int row;

        public static void Bind(SaveLoadPicker picker, InputField field, int row)
        {
            var focus = field.GetComponent<SaveSlotFocus>();
            if (focus == null)
            {
                focus = field.gameObject.AddComponent<SaveSlotFocus>();
                field.onValueChanged.AddListener(focus.Edited);
            }
            focus.picker = picker;
            focus.row = row;
            var end = field.onEndEdit;
            for (int i = 0; i < end.GetPersistentEventCount(); i++)
                if (end.GetPersistentTarget(i) == picker &&
                    end.GetPersistentMethodName(i) == nameof(SaveLoadPicker.OnFieldSelect))
                    end.SetPersistentListenerState(i, UnityEventCallState.Off);
        }

        private void SelectRow()
        {
            if (picker != null && picker.IsInitialized() && picker.OkCancelResult == OkCancel.Picking)
                picker.SetCurrentItem(row);
        }

        private void Edited(string value) => SelectRow();
        public void OnSelect(BaseEventData data) => SelectRow();
        public void OnPointerClick(PointerEventData data)
        {
            // In Load mode the InputField itself is disabled. Its image still receives clicks.
            if (data.button == PointerEventData.InputButton.Left) SelectRow();
        }
    }
}
