#if DEMO_HOOKS
using System.Collections.Generic;
using System.Linq;

namespace AlUmmahNow.App.Media
{
    /// <summary>CI: 200 long subtitle lines, all different, to time the vowel marks font with.</summary>
    public static class CaptionFontLines
    {
        private const string Words = "نبدأ معا من أول سورة الكهف إن شاء الله تعالى ثم ننتقل بعد ذلك إلى الحديث عن آداب طلب العلم وأهله";

        public static IReadOnlyList<string> Long()
        {
            var words = Words.Split(' ');
            return Enumerable.Range(0, 200)
                .Select(i => string.Join(" ", Enumerable.Range(0, 20).Select(w => words[(i * 7 + w * (1 + i % 5)) % words.Length] + (w % 4 == 0 ? "" : "ي"))))
                .ToList();
        }
    }
}
#endif
