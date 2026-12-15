using UnityEngine;

namespace CareerMode.Core
{
    public static class CareerLog
    {
        private const string Prefix = "[CareerMode] ";
        public static void Info(string msg)  { Debug.Log(Prefix + msg); }
        public static void Warn(string msg)  { Debug.LogWarning(Prefix + msg); }
        public static void Error(string msg) { Debug.LogError(Prefix + msg); }
    }
}
