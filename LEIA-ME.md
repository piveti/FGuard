# FGuard

Controle de horários com AppLocker local, SQLite, Worker e interface WPF com tema WPF-UI.

## Arquitetura

- Core calcula horários locais. O início é inclusivo e o fim exclusivo. Períodos após meia-noite pertencem ao dia de início.
- Data mantém as regras, o histórico e o estado no SQLite existente em ProgramData/FGuard. Uma trava de arquivo coordena o Worker e a recuperação.
- Worker consulta o estado a cada 15 segundos. A ferramenta Recovery funciona com o Worker parado.
- A visão geral da interface lê o banco compartilhado pela abstração `RuleRepository`. Ela não inicializa um banco ausente e consulta apenas regras vinculadas ao SID do usuário atual.
- Reconcile.ps1 consulta a política local, reconhece regras de negação por nome, descrição e GUID, salva o XML anterior com timestamp e hash e verifica a versão antes da escrita.
- A recuperação restaura somente as regras FGuard do backup na política local atual. As demais regras e os modos das coleções são mantidos.

## Compilar

Instale o SDK .NET 10 e restaure os pacotes NuGet.

```powershell
dotnet restore FGuard.slnx
dotnet build FGuard.slnx
dotnet run --project FGuard.Tests
powershell -NoProfile -File FGuard.Tests/Policy.Tests.ps1
```

Para verificar a compilação sem os pacotes NuGet, quando o framework ASP.NET Core estiver instalado, use `dotnet build FGuard.slnx -p:OfflineBuild=true -p:UseWpfUi=false`. Essa variante omite a integração Windows Service e o tema WPF-UI. Não a utilize para instalar o serviço.

## Preparar uma VM

Use uma VM Windows compatível com AppLocker, com snapshot e acesso administrativo pelo console. Revise os scripts antes de executá-los. Inicialize um armazenamento novo com Setup/Initialize-Storage.ps1 em PowerShell administrativo. O script recusa uma pasta existente. Preserve o banco existente e suas permissões.

Publique em pastas protegidas de Program Files, com a configuração normal de compilação.

```powershell
dotnet publish FGuard.App -c Release -o 'C:\Program Files\FGuard\App'
dotnet publish FGuard.Worker -c Release -o 'C:\Program Files\FGuard\Worker'
dotnet publish FGuard.Recovery -c Release -o 'C:\Program Files\FGuard\Recovery'
```

Os diretórios Worker e Recovery devem conter Reconcile.ps1. O script e os executáveis devem ser graváveis somente por administradores e SYSTEM. A interface precisa de acesso administrativo ao armazenamento protegido. Para instalar manualmente na VM, revise Setup/Install-Service.ps1 e informe -WorkerDirectory. O script registra o serviço sem iniciá-lo. Inicie-o somente após revisar a instalação.

## Modos

- Simulação é o padrão. Registra horários previstos e consulta a política para detectar regras persistentes. Não modifica políticas.
- Auditoria registra previsões e remove regras FGuard locais ao entrar no modo. Não muda a coleção Exe para AuditOnly. Eventos 8003 e 8004 de regras FGuard são coletados durante a sincronização. A auditoria de imposição nativa depende da configuração da coleção pelo administrador.
- Bloqueio exige confirmação administrativa na ferramenta Recovery. Requer máquina fora de domínio e coleção Exe local habilitada com uma regra explícita Allow Everyone *. Essa base ampla é adequada apenas ao laboratório isolado. Revise-a com o administrador. Não aplique em produção.

Para alterar o modo, execute `FGuard.Recovery.exe` em um terminal elevado e use o menu ou os comandos documentados abaixo. Teste com um executável não essencial e confira a política local e os eventos. A sincronização é periódica. Processos já abertos continuam em execução.

## Estado da interface

A visão geral consulta regras, histórico, modo configurado, trava de emergência e os campos de status do Worker no SQLite compartilhado. A interface atualiza a leitura a cada 15 segundos. O heartbeat recente indica uma gravação recente do Worker no banco, sem representar um canal de conexão direta ou comprovar que uma política está aplicada. O campo de modo indica somente a configuração persistida. Regras na agenda são calculadas com o horário local e não representam bloqueios confirmados.

Quando o armazenamento não existe ou não pode ser lido, totais e atividade são mostrados como indisponíveis, sem substituição por zero. A navegação para Regras, Histórico e Configurações e os comandos de criação e segurança ainda não têm fluxos completos. A tela de Regras será o próximo incremento. Serviços do Windows e sites não são representados como regras compatíveis.

## Emergência e recuperação

O botão Desativar bloqueios solicita elevação, grava uma trava persistente, registra emergência no SQLite e solicita a remoção das regras locais FGuard. Se o SQLite falhar, a ferramenta ainda tenta remover as regras usando a trava em arquivo. Em caso de erro, confira a política pelo console administrativo da VM. O Worker respeita a trava até reativação explícita.

Com o Worker parado ou indisponível, abra PowerShell administrativo na pasta Recovery.

```powershell
.\FGuard.Recovery.exe list
.\FGuard.Recovery.exe export 'C:\Temp\fguard-rules.json'
.\FGuard.Recovery.exe emergency
.\FGuard.Recovery.exe restore 'C:\ProgramData\FGuard\arquivo.policy.json'
```

O export contém somente regras reconhecidas como FGuard. Os backups de política ficam no armazenamento protegido e incluem a política local completa para inspeção. A restauração exige confirmação e valida o hash. Ela pode reinstalar bloqueios FGuard e mantém a sincronização suspensa. Para liberar os bloqueios restaurados, execute emergency. Para reativar a sincronização, execute block e confirme BLOQUEAR. Os comandos simulation e audit também exigem acesso administrativo.

## Limitações e riscos

A identificação por metadados não é prova criptográfica de autoria. Administradores podem criar regras com os mesmos identificadores. Regras corporativas efetivas podem continuar bloqueando programas após a remoção das regras locais. A ferramenta recusa alterações em máquinas associadas a domínio. Não administra políticas MDM ou de domínio.

O AppLocker não oferece comparação e troca atômica para essa operação. Há uma janela entre a verificação e a gravação. Evite edições simultâneas e mantenha o snapshot. O hash detecta corrupção do backup e depende da proteção por ACL para integridade contra alterações não autorizadas.

A validação de caminhos rejeita Windows, instalação FGuard, caminhos UNC, curingas e pontos de nova análise. Regras por caminho podem ser contornadas por cópias do executável. A resolução de permissões e caminhos exige validação adicional em ambiente real.

Os testes de política usam XML em memória e funções puras. A aplicação real, os eventos, a elevação, a restauração e a integração com o serviço precisam de validação em VM. Nenhum teste automatizado altera políticas reais ou inicia serviços.

