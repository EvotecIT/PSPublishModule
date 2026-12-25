function Get-Nested { "nested in $(Split-Path -Leaf $PSScriptRoot)" }
class Base { [string] Hello() { return "hello from $($this.GetType().Name)" } }
