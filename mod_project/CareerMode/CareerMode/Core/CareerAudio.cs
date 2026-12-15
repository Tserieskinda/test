using System;
using System.Reflection;
using HarmonyLib;
using SFS.Audio;

namespace CareerMode.Core
{
    /// <summary>
    /// Plays native SFS UI sounds safely across all scenes.
    /// Uses SoundPlayer.main.clickSound / denySound and optional reflected SFS effects.
    /// </summary>
    public static class CareerAudio
    {
        private static bool resolvedOptional;
        private static FieldInfo completeSoundField;
        private static FieldInfo pickupSoundField;

        private static void EnsureOptionalFields()
        {
            if (resolvedOptional) return;
            resolvedOptional = true;
            try
            {
                completeSoundField = AccessTools.Field(typeof(SoundPlayer), "completeSound")
                                  ?? AccessTools.Field(typeof(SoundPlayer), "unlockSound");
                pickupSoundField = AccessTools.Field(typeof(SoundPlayer), "pickupPartSound")
                                ?? AccessTools.Field(typeof(SoundPlayer), "attachPartSound");
            }
            catch { }
        }

        public static void PlayClick()
        {
            try
            {
                if (SoundPlayer.main != null && SoundPlayer.main.clickSound != null)
                    SoundPlayer.main.clickSound.Play();
            }
            catch { }
        }

        public static void PlayDeny()
        {
            try
            {
                if (SoundPlayer.main != null && SoundPlayer.main.denySound != null)
                    SoundPlayer.main.denySound.Play();
            }
            catch { }
        }

        public static void PlaySuccess()
        {
            try
            {
                if (SoundPlayer.main == null) return;
                EnsureOptionalFields();

                SoundEffect fx = null;
                if (completeSoundField != null)
                    fx = completeSoundField.GetValue(SoundPlayer.main) as SoundEffect;
                if (fx == null && pickupSoundField != null)
                    fx = pickupSoundField.GetValue(SoundPlayer.main) as SoundEffect;
                if (fx == null)
                    fx = SoundPlayer.main.clickSound;

                if (fx != null)
                    fx.Play();
            }
            catch { }
        }
    }
}
