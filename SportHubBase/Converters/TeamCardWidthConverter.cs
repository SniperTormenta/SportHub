using System;
using System.Globalization;
using System.Windows.Data;

namespace SportHubBase.Converters
{
    public sealed class TeamCardWidthConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            // Ширина ячейки включает 12 единиц на интервал между карточками.
            const double minimum = 248;
            if (!(values[0] is double width) || width <= 0 || !(values[1] is int count) || count < 1)
                return minimum;

            int columns = Math.Max(1, Math.Min(count, (int)(width / minimum)));
            // Если число рядов не вырастет, распределяем команды равномернее (например, 2+2 вместо 3+1).
            int rows = (int)Math.Ceiling((double)count / columns);
            int balanced = (int)Math.Ceiling((double)count / rows);
            if (width / balanced <= 420) columns = balanced;
            return Math.Min(420, Math.Floor(width / columns));
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
