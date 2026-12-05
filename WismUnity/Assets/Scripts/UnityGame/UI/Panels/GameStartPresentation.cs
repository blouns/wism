using System;
using System.Collections;
using Assets.Scripts.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>The brief new-game interlude; scene loading remains the setup screen's responsibility.</summary>
public sealed class GameStartPresentation : MonoBehaviour
{
    private GameObject overlay;
    private AudioSource audioSource;
    private Selectable[] controls;
    private bool[] enabledControls;
    private GameObject previousSelection;

    public bool IsPresenting { get; private set; }

    public bool Begin(Action completed)
    {
        if (IsPresenting || !isActiveAndEnabled) return false;
        if (completed == null) throw new ArgumentNullException(nameof(completed));
        var canvas = GetComponentInParent<Canvas>();
        var artwork = Resources.Load<Texture2D>("UI/Startup/LetTheWarBegin");
        var clip = Resources.Load<AudioClip>("UI/Startup/LetTheBattleBegin");
        if (canvas == null || artwork == null || clip == null)
        {
            Debug.LogWarning("New-game presentation assets are unavailable; continuing game initialization.");
            return false;
        }

        IsPresenting = true;
        StartCoroutine(Present(canvas.rootCanvas, artwork, clip, completed));
        return true;
    }

    private IEnumerator Present(Canvas canvas, Texture2D artwork, AudioClip clip, Action completed)
    {
        try
        {
            controls = canvas.GetComponentsInChildren<Selectable>(true);
            enabledControls = new bool[controls.Length];
            for (int i = 0; i < controls.Length; i++)
            {
                enabledControls[i] = controls[i].interactable;
                controls[i].interactable = false;
            }
            if (EventSystem.current != null)
            {
                previousSelection = EventSystem.current.currentSelectedGameObject;
                EventSystem.current.SetSelectedGameObject(null);
            }

            overlay = new GameObject("GameStartPresentation", typeof(RectTransform), typeof(Image));
            overlay.transform.SetParent(canvas.transform, false);
            Stretch((RectTransform)overlay.transform);
            overlay.GetComponent<Image>().color = Color.black;

            var frame = new GameObject("ArtworkFrame", typeof(RectTransform));
            frame.transform.SetParent(overlay.transform, false);
            var frameRect = (RectTransform)frame.transform;
            frameRect.anchorMin = new Vector2(.05f, .05f);
            frameRect.anchorMax = new Vector2(.95f, .95f);
            frameRect.offsetMin = frameRect.offsetMax = Vector2.zero;
            var image = new GameObject("LetTheWarBegin", typeof(RectTransform), typeof(RawImage), typeof(AspectRatioFitter));
            image.transform.SetParent(frame.transform, false);
            image.GetComponent<RawImage>().texture = artwork;
            image.GetComponent<RawImage>().raycastTarget = false;
            var fit = image.GetComponent<AspectRatioFitter>();
            fit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fit.aspectRatio = (float)artwork.width / artwork.height;

            audioSource = overlay.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.loop = false;
            audioSource.spatialBlend = 0f;
            audioSource.clip = clip;
            Canvas.ForceUpdateCanvases();
            // Render the artwork before audio starts. Never change the user's listener settings.
            yield return null;
            if (MayPlayAudio(Application.isBatchMode, Environment.GetCommandLineArgs(), AudioListener.pause, AudioListener.volume))
                audioSource.Play();
            yield return new WaitForSecondsRealtime(Mathf.Max(1f, clip.length));
        }
        finally
        {
            Clear();
        }
        completed();
    }

    public static bool MayPlayAudio(bool batchMode, string[] arguments, bool listenerPaused, float listenerVolume)
    {
        return !UnityManager.RequiresSilentAudio(batchMode, arguments) && !listenerPaused && listenerVolume > 0f;
    }

    private void OnDisable()
    {
        StopAllCoroutines();
        Clear();
    }

    private void Clear()
    {
        if (audioSource != null) audioSource.Stop();
        if (overlay != null)
        {
            overlay.SetActive(false);
            Destroy(overlay);
        }
        if (controls != null)
            for (int i = 0; i < controls.Length; i++)
                if (controls[i] != null) controls[i].interactable = enabledControls[i];
        if (previousSelection != null && EventSystem.current != null && previousSelection.activeInHierarchy)
            EventSystem.current.SetSelectedGameObject(previousSelection);
        controls = null;
        enabledControls = null;
        previousSelection = null;
        overlay = null;
        audioSource = null;
        IsPresenting = false;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }
}
