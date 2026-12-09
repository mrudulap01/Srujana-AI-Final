using UnityEngine;

namespace SurgiTwin.Simulation.Laser
{
    public enum LaserType { HolmiumYAG, ThuliumFibre }

    /// <summary>
    /// One laser machine model. The numbers below are TEST PLACEHOLDERS of typical magnitude,
    /// not a specific manufacturer's datasheet. Replace them for the machine you want to model.
    /// </summary>
    [CreateAssetMenu(fileName = "LaserProfile", menuName = "SurgiTwin/Laser Profile")]
    public class LaserProfile : ScriptableObject
    {
        public string displayName = "Ho:YAG (test)";
        public LaserType laserType = LaserType.HolmiumYAG;
        public float wavelengthNm = 2120f;

        [Header("Allowed ranges (TEST PLACEHOLDERS)")]
        public float minEnergyJ = 0.2f;
        public float maxEnergyJ = 6f;
        public float minFrequencyHz = 1f;
        public float maxFrequencyHz = 80f;
        public float minPulseDurationUs = 150f;
        public float maxPulseDurationUs = 1200f;
        public float maxAveragePowerW = 120f;
        public float[] fibreDiametersUm = { 200f, 273f, 365f, 550f };

        [Header("Defaults when this profile is selected")]
        public float defaultEnergyJ = 0.8f;
        public float defaultFrequencyHz = 10f;
        public float defaultPulseDurationUs = 350f;
        public int defaultFibreIndex = 2;

        public static LaserProfile CreateHolmium()
        {
            var p = CreateInstance<LaserProfile>();
            p.name = "LaserProfile_HoYAG";
            p.displayName = "Ho:YAG (test)";
            p.laserType = LaserType.HolmiumYAG;
            p.wavelengthNm = 2120f;
            p.minEnergyJ = 0.2f; p.maxEnergyJ = 6f;
            p.minFrequencyHz = 1f; p.maxFrequencyHz = 80f;
            p.minPulseDurationUs = 150f; p.maxPulseDurationUs = 1200f;
            p.maxAveragePowerW = 120f;
            p.fibreDiametersUm = new float[] { 200f, 273f, 365f, 550f };
            p.defaultEnergyJ = 0.8f; p.defaultFrequencyHz = 10f;
            p.defaultPulseDurationUs = 350f; p.defaultFibreIndex = 2;
            return p;
        }

        public static LaserProfile CreateThulium()
        {
            var p = CreateInstance<LaserProfile>();
            p.name = "LaserProfile_Thulium";
            p.displayName = "Thulium fibre (test)";
            p.laserType = LaserType.ThuliumFibre;
            p.wavelengthNm = 1940f;
            p.minEnergyJ = 0.05f; p.maxEnergyJ = 6f;
            p.minFrequencyHz = 5f; p.maxFrequencyHz = 500f;
            p.minPulseDurationUs = 200f; p.maxPulseDurationUs = 2000f;
            p.maxAveragePowerW = 60f;
            p.fibreDiametersUm = new float[] { 200f, 273f, 365f, 550f };
            p.defaultEnergyJ = 0.5f; p.defaultFrequencyHz = 20f;
            p.defaultPulseDurationUs = 500f; p.defaultFibreIndex = 1;
            return p;
        }
    }
}