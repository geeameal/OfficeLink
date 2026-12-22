// SPDX-License-Identifier: MPL-2.0
using System.Windows;
namespace OfficeLink.Desktop;
public static class Program
{
    [STAThread]
    public static void Main() =>
        new Application().Run(new OfficeWindow());
}
