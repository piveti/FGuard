# Integração e validação 2.6

## Diário

O cliente grava a intenção antes do envio e registra estado desconhecido antes
de transmitir. Um resultado confirmado é gravado separadamente. Uma queda entre
essas etapas deixa a solicitação recuperável. Ausência de resultado e timeout
mantêm o estado desconhecido. Reenvio exige ação explícita, capacidade atual,
consulta autenticada e o mesmo RequestId e conteúdo.

O diário usa DPAPI do usuário atual e diretório local com DACL protegida para
esse usuário. Falha de proteção ou gravação impede envio. A vinculação inclui
SID do cliente, SID esperado do servidor, pipe e identificador da instância.
Configure `FGUARD_SERVICE_INSTANCE_ID` como GUID exclusivo por banco/ambiente
na configuração confiável do Worker. Gere outro identificador ao trocar ou
restaurar o banco em outro ambiente. Sem esse valor a recuperação mutável fica
indisponível. O servidor rejeita identificadores divergentes. A identidade
Windows do servidor continua sendo verificada pelo cliente.

O conteúdo é protegido e limitado aos campos do comando. Entradas confirmadas
do ambiente consultado expiram após 30 dias. Entradas preparadas e desconhecidas
permanecem até resolução. O limite de 256 entradas impede novos envios quando
atingido. Entradas de outros ambientes exigem revisão na configuração original.
O diário não autoriza operações nem substitui a idempotência do serviço.

## Evidências automatizadas

Os testes usam banco temporário, pipe local real, política explícita de teste e
adaptador de política simulado. Cobrem resposta perdida após commit, consulta
após reabertura, reinício do servidor, replay, conflito, desabilitação, exclusão,
interrupção após aplicação simulada, emergência e preservação de política externa.
O teste integrado do diário usa proteção AES-GCM exclusiva da fixture.
A sondagem DPAPI nativa informa a indisponibilidade e verifica que
o envio é recusado. A fixture não habilita mutações no Worker de produção.

## Roteiro Windows em VM autorizada

1. Obtenha autorização explícita para uma VM descartável. Registre edição,
   build, arquitetura, compatibilidade do AppLocker, serviços e snapshot.
   Execute `Setup/Inspect-ValidationEnvironment.ps1` na VM. O parâmetro
   `-IncludePolicySummary` acrescenta consultas somente leitura, sujeitas às
   permissões disponíveis. Ausência de acesso deve ser registrada.
2. Prepare conta de recuperação separada e confirme acesso ao executável
   independente FGuard.Recovery e aos backups. Use um executável inofensivo
   exclusivo fora das pastas do Windows e do FGuard. Registre SID e caminho
   do alvo apenas no registro privado da VM.
3. Com contas distintas pré-provisionadas, confirme identidade do servidor,
   impersonação do cliente e recusa de consultas de outro proprietário.
   Inspecione a DACL efetiva do pipe e os direitos efetivos do cliente para
   criação de instância, WRITE_DAC e WRITE_OWNER. Teste também conexão remota
   e pipe previamente ocupado por outra identidade. A falha de criação de
   uma segunda instância isoladamente pode decorrer do limite de instâncias.
4. Teste Simulação e Auditoria, registrando configuração observada e execução
   permitida. Para Bloqueio, use exclusivamente procedimento administrativo
   aprovado na VM e o alvo inofensivo. A aplicação automática desta versão
   permanece desativada. A validação completa do reconciliador real exige
   uma execução de teste especificamente revisada e autorizada na VM.
5. Compare política local e efetiva com tentativas permitidas e negadas.
   Teste desabilitação, exclusão, remoção, reinício e suspensão/retomada.
   Pelo Recovery independente, use `list` para consultar e `emergency`
   para a recuperação autorizada. Confira o resultado real e restaure o
   snapshot ao terminar. Registre falhas e divergências.

## WPF

Na VM, conecte uma instância de teste isolada e confira dados persistidos,
pesquisa, filtros, seleção, Tab/Shift+Tab, foco no primeiro erro, descarte,
serviço indisponível e resultado desconhecido. Repita em 100%, 125%, 150% e
200%, alto contraste, largura mínima, maximização e monitores com DPI distinto.
Registre cada combinação efetivamente testada.

## Checklist de liberação

- [ ] Política de autorização de produto aprovada, incluindo autocontrole.
- [ ] Contas distintas, ACL efetiva, conexão remota e impostor validados.
- [ ] DPAPI e recuperação após encerramento aprovados em perfil Windows real.
- [ ] Idempotência, concorrência e reenvio aprovados em ambiente representativo.
- [ ] AppLocker real, remoção e Recovery aprovados na VM.
- [ ] Edições/builds Windows e matriz WPF documentadas.
- [ ] Pendências críticas resolvidas e revisão de segurança concluída.

Nenhum item pendente autoriza habilitar mutações ou aplicação automática.
