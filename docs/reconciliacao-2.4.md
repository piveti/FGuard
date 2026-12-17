# Reconciliação 2.4

## Operação

O Worker consulta a configuração local a cada 15 segundos. A trava `PolicyGate`
também é utilizada pelo Recovery. Sob essa trava, uma reivindicação persistida
identifica a execução. Após queda, o próximo detentor pode substituir a
reivindicação abandonada. Nenhuma transação SQLite permanece aberta durante
consultas ou operações externas.

A outbox é imutável. O reconciliador exige trabalho para a revisão atual de cada
regra, incluindo tombstones, e calcula o estado desejado a partir dos heads,
modo e agenda atuais. Revisões antigas permanecem disponíveis para auditoria.
A consulta anterior à aplicação evita repetir uma alteração já observada após
interrupção. A trava e a consulta posterior não tornam SQLite e Windows
atômicos. O Recovery continua independente e utiliza a mesma trava. A trava de
emergência é verificada antes da operação externa.

Observações incluem revisão, modo, janela local, intenção e instante. A revisão
é uma correlação SQLite, pois não é representada na política Windows. A
verificação compara identificador, SID, caminho e habilitação da coleção local.
Não comprova política efetiva de domínio, execução bloqueada ou resultado de
uma tentativa concreta. Ausência só é confirmada após consulta bem-sucedida.
Evidência antiga, contexto alterado ou emergência tornam a observação obsoleta.
Falhas transitórias usam espera crescente limitada. Falhas classificadas como
permanentes exigem mudança de contexto para nova tentativa.

O Worker mantém aplicação automática desativada. O adaptador de escrita existe
para integração controlada futura e reutiliza o script existente, que
identifica regras gerenciadas e preserva as demais no XML. Alterações externas
concorrentes ainda exigem validação em VM. Regras gerenciadas sem head
correspondente impedem aplicação normal. O canal existente oferece consulta
autorizada da observação e mantém mutações bloqueadas.

## Migração explícita

Antes de migrar, pare os processos que escrevem no banco e faça backup consistente
do SQLite, incluindo WAL/SHM quando presentes, ou use a API de backup SQLite.
Preserve ACLs e valide a restauração em cópia isolada. A migração 2.2 deve existir.
`ReconcileStore.Migrate()` cria as tabelas 2.4 em uma transação e é idempotente.
O Worker não executa migrações. Não remova nem recrie o banco para corrigir
incompatibilidades. Versões anteriores não interpretam observações 2.4.
Para voltar a uma versão anterior, valide em VM a compatibilidade e use o backup
se necessário, considerando as alterações posteriores ao backup.

## Validação em VM

1. Use snapshot de VM descartável, edição Windows compatível, conta de recuperação
   separada e executável inofensivo fora das pastas protegidas. Confirme o
   procedimento independente do Recovery antes de qualquer política.
2. Registre política local e efetiva, estado do serviço e backup. Valide
   Simulação e Auditoria com evidências de eventos e ausência de bloqueio real.
3. Após aprovação administrativa e validação das autorizações, teste Bloqueio
   somente no alvo inofensivo. Compare configuração e tentativa real. Teste
   desabilitação, exclusão, remoção, reinício e recuperação por console.
4. Teste interrupção antes e depois da alteração, mudança de revisão e agenda,
   política externa preservada e emergência concorrente. Restaure o snapshot
   após conferir o Recovery.
5. Com contas distintas, verifique ACL efetiva, recusa de criação de instância,
   alteração de ACL/proprietário, conexão remota e servidor impostor. Confirme
   identidade dedicada e verificação do token do servidor antes do envio.
   Testes na mesma conta não comprovam isolamento entre usuários.

O descritor do pipe concede ao cliente direitos específicos sem
`FILE_CREATE_PIPE_INSTANCE`, `WRITE_DAC` ou `WRITE_OWNER`. A criação solicita
rejeição de clientes remotos e primeira instância. O cliente usa nível de
identificação e verifica a identidade Windows do servidor. A confiança depende
da conta dedicada e da proteção dos binários e da configuração. Essas garantias
dependem de testes reais com contas distintas e ambiente remoto.

Os testes automatizados de reconciliação usam SQLite temporário e adaptador
simulado. Eles não validam a eficácia do AppLocker.
