using System.Runtime.InteropServices;


// Setting ComVisible to false makes the types in this assembly not visible 
// to COM components.  If you need to access a type in this assembly from 
// COM, set the ComVisible attribute to true on that type.
[assembly: ComVisible(false)]

// The following GUID is for the ID of the typelib if this project is exposed to COM
[assembly: Guid("7b77ea41-110a-4940-aab3-95b3fd73f6ec")]

// LAMBDA BOSS PATCH (hints after a line break): lets lambda-boss.Tests unit-test FormulaParser.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("lambda-boss.Tests")]

// LAMBDA BOSS PATCH (LAMBDA skeleton, spec 0021): lets lambda-boss read the function and argument
// under the caret with the same parser the hints use.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("lambda-boss")]
