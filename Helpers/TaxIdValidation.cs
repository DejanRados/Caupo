namespace Caupo.Helpers
{
    internal static class TaxIdValidation
    {
        internal static bool HasDigits(string value, int length)
        {
            return value.Length == length &&
                   value.All(c => c >= '0' && c <= '9') &&
                   value.Any(c => c != '0');
        }

        // PIB Srbije i OIB Hrvatske - ISO 7064 MOD 11,10

        internal static bool IsValidMod1110(string value)
        {
            int kontrola = 10;

            for (int i = 0; i < value.Length - 1; i++)
            {
                kontrola = (kontrola + value[i] - '0') % 10;

                if (kontrola == 0)
                    kontrola = 10;

                kontrola = kontrola * 2 % 11;
            }

            return (11 - kontrola) % 10 == value[^1] - '0';
        }

        // JIB Bosne i Hercegovine

        internal static bool IsValidJib(string value)
        {
            if (!HasDigits(value, 13))
                return false;

            // Identifikacioni brojevi koje dodjeljuje UIO.
            if (value.StartsWith("41", StringComparison.Ordinal))
                return true;

            int grupa = int.Parse(value[..2]);

            if (grupa < 42 || grupa > 49)
                return false;

            int suma = 0;

            for (int i = 0; i < 12; i++)
                suma += (value[i] - '0') * (7 - i % 6);

            int kontrola = 11 - suma % 11;

            if (kontrola >= 10)
                kontrola = 0;

            if (kontrola != value[12] - '0')
                return false;

            // RS samostalni preduzetnici imaju dodatnu kontrolnu cifru.
            if (grupa == 45)
            {
                suma = 0;

                for (int i = 0; i < 8; i++)
                    suma += (value[i] - '0') * (9 - i);

                kontrola = 11 - suma % 11;

                if (kontrola >= 10)
                    kontrola = 0;

                if (kontrola != value[8] - '0')
                    return false;
            }

            return true;
        }
    }
}