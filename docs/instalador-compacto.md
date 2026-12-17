# Instalador compacto do FGuard

O build padrão gera `artifacts/installer/FGuard-Setup.exe` como um único arquivo para Windows x64. Os componentes são publicados como framework-dependent e compartilham o runtime instalado no Windows. Isso evita empacotar três cópias do .NET.

## Pré-requisito

Instale o **.NET 10 Desktop Runtime x64** na VM antes de abrir o instalador. Ele inclui o runtime .NET necessário também pelo Worker e Recovery. Visual Studio e SDK não são necessários. Baixe o runtime pela [página oficial do .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

O instalador não inclui nem instala esse pré-requisito. Para uma VM sem acesso à internet, baixe previamente o instalador oficial do Desktop Runtime e transfira-o junto com o FGuard.

## Gerar

No repositório, execute:

```powershell
.\Setup\Build-Installer.ps1 -RuntimeVersion 10.0.16 -Force
```

O parâmetro `-SelfContained` opta por publicar componentes com runtime embutido. Isso aumenta bastante o arquivo e não é necessário quando o Desktop Runtime estiver instalado.

Este pacote é destinado ao laboratório. Ele não habilita mutações nem aplicação automática de políticas. Teste em um snapshot da VM e confira o hash antes de transferi-lo.
