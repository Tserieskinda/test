using System;
using UnityEngine;

namespace CareerMode.Ui
{
    /// <summary>
    /// Smooth unscaled-time UI animator for SFS Career modals, popups, and unlock card pulses.
    /// Uses CanvasGroup alpha and RectTransform scale with EaseOutCubic curves.
    /// </summary>
    public class UiAnimator : MonoBehaviour
    {
        private CanvasGroup group;
        private RectTransform scaleTarget;

        private bool animatingFade;
        private float fadeElapsed;
        private float fadeDuration;
        private float startAlpha, endAlpha;
        private Vector3 startScale, endScale;
        private Action onFadeComplete;

        private bool animatingPulse;
        private float pulseElapsed;
        private float pulseDuration;
        private RectTransform pulseTarget;
        private float pulsePeakScale;

        public void Configure(CanvasGroup canvasGroup, RectTransform targetTransform)
        {
            group = canvasGroup;
            scaleTarget = targetTransform;
        }

        public void PlayOpen(float duration = 0.17f, float fromScale = 0.94f)
        {
            if (group != null) group.alpha = 0f;
            if (scaleTarget != null) scaleTarget.localScale = Vector3.one * fromScale;

            animatingFade = true;
            fadeElapsed = 0f;
            fadeDuration = Mathf.Max(0.05f, duration);
            startAlpha = 0f;
            endAlpha = 1f;
            startScale = Vector3.one * fromScale;
            endScale = Vector3.one;
            onFadeComplete = null;
        }

        public void PlayClose(Action onFinished, float duration = 0.12f, float toScale = 0.96f)
        {
            animatingFade = true;
            fadeElapsed = 0f;
            fadeDuration = Mathf.Max(0.04f, duration);
            startAlpha = group != null ? group.alpha : 1f;
            endAlpha = 0f;
            startScale = scaleTarget != null ? scaleTarget.localScale : Vector3.one;
            endScale = Vector3.one * toScale;
            onFadeComplete = onFinished;
        }

        public void PlayPulse(RectTransform target, float peakScale = 1.09f, float duration = 0.24f)
        {
            if (target == null) return;
            pulseTarget = target;
            pulsePeakScale = peakScale;
            pulseDuration = Mathf.Max(0.08f, duration);
            pulseElapsed = 0f;
            animatingPulse = true;
        }

        private void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

            if (animatingFade)
            {
                fadeElapsed += dt;
                float t = Mathf.Clamp01(fadeElapsed / fadeDuration);
                float eased = 1f - Mathf.Pow(1f - t, 3f);

                if (group != null)
                    group.alpha = Mathf.Lerp(startAlpha, endAlpha, eased);
                if (scaleTarget != null)
                    scaleTarget.localScale = Vector3.Lerp(startScale, endScale, eased);

                if (t >= 1f)
                {
                    animatingFade = false;
                    if (group != null) group.alpha = endAlpha;
                    if (scaleTarget != null) scaleTarget.localScale = endScale;
                    Action cb = onFadeComplete;
                    onFadeComplete = null;
                    if (cb != null) cb();
                }
            }

            if (animatingPulse)
            {
                if (pulseTarget == null)
                {
                    animatingPulse = false;
                    return;
                }
                pulseElapsed += dt;
                float t = Mathf.Clamp01(pulseElapsed / pulseDuration);
                float wave = Mathf.Sin(t * Mathf.PI);
                float s = Mathf.Lerp(1f, pulsePeakScale, wave);
                pulseTarget.localScale = Vector3.one * s;
                if (t >= 1f)
                {
                    pulseTarget.localScale = Vector3.one;
                    animatingPulse = false;
                }
            }
        }
    }
}
