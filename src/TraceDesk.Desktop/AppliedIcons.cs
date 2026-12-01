using System.Globalization;
using System.Windows.Data;
namespace TraceDesk.Desktop;
public sealed class AppliedIcons : IValueConverter
{
    public object Convert(object value,Type target,object parameter,CultureInfo culture)=>
        (value as string ?? "").Split(" · ",StringSplitOptions.RemoveEmptyEntries).Select(tool=>tool switch{
            "Подмена"=>IconKind.Map,"Скрипт"=>IconKind.Script,"Брейкпоинт"=>IconKind.Pause,_=>IconKind.Send}).ToArray();
    public object ConvertBack(object value,Type target,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
