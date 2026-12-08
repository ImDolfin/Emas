namespace Emas.Sample
{
    /// <summary>Named appearances defined by the application assembly.</summary>
    public static class CarVariants
    {
        /// <summary>Identifies the small car appearance.</summary>
        public static readonly Variant SmallCar = new Variant("small-car");

        /// <summary>Identifies the large car appearance.</summary>
        public static readonly Variant LargeCar = new Variant("large-car");

        /// <summary>Identifies the truck appearance.</summary>
        public static readonly Variant Truck = new Variant("truck");

        /// <summary>The SDK appearance code for a small car.</summary>
        internal const int SmallCarCode = 0;

        /// <summary>The SDK appearance code for a large car.</summary>
        internal const int LargeCarCode = 1;

        /// <summary>The number of appearance codes emitted by the mock SDKs.</summary>
        internal const int AppearanceCount = 3;
    }
}
