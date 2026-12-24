using System.Runtime.CompilerServices;

// P0/GZ-002：让零 NuGet 自测直接驱动引擎内部尾部竞速组件（正常产品程序集不受影响）。
[assembly: InternalsVisibleTo("GeZi.SelfTest")]
