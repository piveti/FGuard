# FGuard — Arquitetura recomendada para regras de executáveis

Se eu estivesse liderando a engenharia do FGuard, estabeleceria uma premissa fundamental para o produto.

**Toda regra de bloqueio deve ser uma intenção rastreável, verificável e reversível.**

Essa distinção é especialmente importante porque estamos desenvolvendo uma aplicação que pode restringir o próprio acesso do usuário ao computador.

Minha proposta combina arquitetura orientada a comandos, reconciliação de estado, persistência transacional e engenharia de confiabilidade, aproveitando a estrutura já construída.

---

# 1. Arquitetura recomendada

Utilizaria padrões consolidados, aplicados proporcionalmente ao tamanho do FGuard.

| Padrão | Aplicação no FGuard |
|---|---|
| MVVM | Separação entre interface, estado e comandos |
| CQRS simplificado | Separação entre consultas e alterações |
| Single Writer | Autoridade central sobre escritas operacionais |
| Desired State Reconciliation | Comparação entre estado desejado e estado efetivo |
| Optimistic Concurrency | Prevenção de sobrescritas concorrentes |
| Idempotência | Prevenção de operações duplicadas |
| Transactional Outbox | Persistência confiável de alterações pendentes |
| State Machine | Controle das transições de estado |
| Least Privilege | Privilégios mínimos para cada componente |
| SRE | Medição objetiva de confiabilidade |

Não há evidência suficiente para afirmar que uma combinação específica seja a mais requisitada pelo mercado. A escolha considera a adequação desses padrões ao problema do FGuard.

## Arquitetura proposta

```text
┌──────────────────────────────────────────────────────┐
│                    FGuard.App                        │
│                     WPF / MVVM                       │
│                                                      │
│  Visão geral    Regras    Histórico    Configurações │
│                                                      │
│            Editor de regras em memória               │
└─────────────────────────┬────────────────────────────┘
                          │
                 Comandos autenticados
                          │
                  Named Pipe local
                          │
┌─────────────────────────▼────────────────────────────┐
│                  FGuard.Worker                       │
│                  Windows Service                     │
│                                                      │
│  Autorização → Validação → Persistência → Reconciliação│
│                                                      │
│            Casos de uso da aplicação                 │
└─────────────┬──────────────────────────┬─────────────┘
              │                          │
              ▼                          ▼
┌─────────────────────────┐   ┌────────────────────────┐
│       FGuard.Data       │   │     Reconcile.ps1     │
│         SQLite          │   │       AppLocker       │
│                         │   │                        │
│  Regras e versões       │   │  Consulta              │
│  Histórico              │   │  Aplicação             │
│  Operações pendentes    │   │  Verificação           │
│  Resultados             │   │  Reversão              │
└─────────────────────────┘   └────────────────────────┘

┌──────────────────────────────────────────────────────┐
│                 FGuard.Recovery                      │
│        Recuperação administrativa independente       │
└──────────────────────────────────────────────────────┘
```

A estrutura atual já oferece boa parte dessa fundação. O trabalho mais importante será estabelecer contratos seguros entre os componentes.

---

# 2. Componentes existentes que eu aproveitaria

| Componente | Situação atual | Decisão |
|---|---|---|
| `BlockRule` | Implementado | Reutilizar e evoluir |
| `RuleEvaluator` | Implementado e testado | Preservar |
| `TargetValidator` | Implementado | Reutilizar e fortalecer |
| `RuleRepository` | Implementado | Evoluir com transações e versões |
| `SqliteConnection` | Implementado | Preservar e complementar |
| `OverviewSnapshotReader` | Implementado | Reutilizar durante a transição |
| `Worker` | Implementado | Tornar autoridade operacional |
| `PolicyGate` | Implementado | Preservar coordenação |
| `EmergencyLatch` | Implementado | Preservar |
| `Reconcile.ps1` | Implementado | Evoluir a verificação |
| `FGuard.Recovery` | Implementado | Manter independente |
| Comunicação autenticada | Ausente | Desenvolver |
| Versionamento de regras | Ausente | Desenvolver |
| Confirmação individual de aplicação | Ausente | Desenvolver |
| Editor funcional | Ausente | Desenvolver |

A proposta é evoluir esses componentes em etapas pequenas, preservando o comportamento atual.

---

# 3. Escrita no SQLite compartilhado

Este seria o primeiro problema a resolver antes de desenvolver o formulário.

Atualmente, temos essencialmente quatro estruturas de persistência.

```text
SQLite
├── rules
├── history
├── seen_events
└── state
```

O repositório atual possui operações como `Save()`, `Delete()` e `SetState()`. Elas atendem operações isoladas, mas ainda precisamos garantir consistência entre operações relacionadas.

## O risco de confirmar cedo demais

```text
1. Usuário cria uma regra.
2. Interface grava a regra no SQLite.
3. Interface informa sucesso.
4. Windows Service está indisponível.
5. AppLocker permanece inalterado.
6. Usuário acredita que o aplicativo está bloqueado.
```

Isso representa uma falha de confiabilidade do produto, ainda que o SQLite tenha funcionado perfeitamente.

## Autoridade central de escrita

O Windows Service seria a autoridade sobre alterações operacionais normais.

| Operação | WPF | Windows Service | Recovery |
|---|:---:|:---:|:---:|
| Editar rascunho | Sim | — | — |
| Consultar regras autorizadas | Sim | Sim | Sim |
| Solicitar criação | Sim | — | — |
| Persistir regra | Não | Sim | — |
| Alterar regra | Solicita | Executa | — |
| Excluir regra | Solicita | Executa | — |
| Aplicar política | Não | Sim | Restrito |
| Executar recuperação | Solicita futuramente | Quando aplicável | Sim |
| Alterar modo administrativo | Não diretamente | Quando autorizado | Sim |

A ferramenta Recovery permaneceria como exceção administrativa independente, coordenada pelo mecanismo de exclusão já existente.

Para usuários comuns, eu migraria progressivamente as consultas para o serviço. O filtro por SID organiza os dados exibidos, mas sozinho não constitui uma barreira de autorização sobre o arquivo SQLite.

Não ampliaria as permissões de escrita da pasta `ProgramData\FGuard` para facilitar a implementação da interface.

---

# 4. Comunicação entre interface e serviço

Para a arquitetura atual, minha escolha seria **Named Pipes locais com autenticação e autorização do Windows**.

```text
FGuard.App
    │
    │  CreateRuleCommand
    │
    ▼
Named Pipe autenticado
    │
    ▼
FGuard.Worker
    │
    ├── Identifica o solicitante
    ├── Verifica autorização
    ├── Valida os dados
    ├── Executa a transação
    └── Retorna o resultado
```

### Por que essa escolha

- Comunicação local sem servidor HTTP.
- Integração com as identidades do Windows.
- Controle de acesso por ACL.
- Suporte a operações assíncronas.
- Possibilidade de cancelamento e timeout.
- Interface sem necessidade de execução administrativa.
- Compatibilidade com a estrutura .NET existente.

A Microsoft documenta o controle de acesso por descritores de segurança e DACLs em [Named Pipe Security and Access Rights](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights).

O serviço deveria autenticar a identidade real do cliente, autorizar cada operação, restringir conexões remotas, validar novamente os parâmetros, limitar tamanho e frequência das mensagens e aceitar somente comandos definidos. A interface também deveria verificar a identidade do serviço.

Existe uma decisão de produto importante para o futuro. Precisamos definir se o FGuard será uma ferramenta de autocontrole, na qual o usuário administra as próprias regras, ou uma ferramenta de controle administrativo, na qual o usuário protegido não pode remover as próprias restrições. Essa decisão altera diretamente o modelo de autorização.

---

# 5. Fluxo exclusivo do FGuard

Minha proposta seria uma experiência de **criação com confirmação verificável**.

```text
  01                02                 03
Rascunho ──────► Persistência ──────► Confirmação
   │                 │                  │
   ▼                 ▼                  ▼
 Em memória        SQLite            Windows
 Editável          Versionado        Verificado
 Cancelável        Recuperável       Monitorado
```

Essas três etapas teriam representações próprias na interface.

## Etapa 1 — Rascunho

O usuário clica em **Nova regra**. Um painel lateral se abre, preservando o contexto da listagem.

```text
┌──────────────────────────────────────────┐
│ Nova regra                            ×  │
│ Rascunho                                 │
│                                          │
│ NOME DA REGRA                            │
│ ┌──────────────────────────────────────┐ │
│ │ Bloquear jogos durante o trabalho    │ │
│ └──────────────────────────────────────┘ │
│                                          │
│ EXECUTÁVEL                               │
│ ┌───────────────────────────┐ ┌────────┐ │
│ │ C:\Apps\Jogo\Jogo.exe    │ │ Buscar │ │
│ └───────────────────────────┘ └────────┘ │
│                                          │
│ DIAS DA SEMANA                           │
│ [S] [T] [Q] [Q] [S]  S   D              │
│                                          │
│ INÍCIO                 TÉRMINO           │
│ ┌──────────────┐       ┌──────────────┐ │
│ │ 08:00        │       │ 18:00        │ │
│ └──────────────┘       └──────────────┘ │
│                                          │
│ MENSAGEM                                 │
│ ┌──────────────────────────────────────┐ │
│ │ Horário reservado para o trabalho.   │ │
│ └──────────────────────────────────────┘ │
│                                          │
│ Habilitar regra                    [●]   │
│                                          │
│ ──────────────────────────────────────── │
│ Seg. a sex., das 08h às 18h              │
│ Aplicável ao usuário atual               │
│                                          │
│        Cancelar          Salvar regra    │
└──────────────────────────────────────────┘
```

Nesse momento não há escrita no SQLite nem alteração no AppLocker. Validações locais aparecem imediatamente e o usuário pode cancelar sem efeitos colaterais.

O formulário usaria um modelo próprio, como `RuleDraft`, separado de `BlockRule`. Isso evita que mudanças no formulário alterem acidentalmente uma regra já carregada.

Enquanto o usuário preenche os horários, o FGuard pode apresentar uma previsão de agenda calculada pela mesma lógica do backend. Por exemplo, a próxima janela programada.

## Etapa 2 — Persistência

Ao clicar em **Salvar regra**, a interface envia ao serviço uma solicitação identificável. Exemplo conceitual.

```json
{
  "requestId": "b290c50d-96e3-470c-b366-98c47dd07dd1",
  "operation": "CreateRule",
  "protocolVersion": 1,
  "rule": {
    "appName": "Bloquear jogos",
    "executablePath": "C:\\Apps\\Jogo\\Jogo.exe",
    "startTime": "08:00",
    "endTime": "18:00",
    "days": [1, 2, 3, 4, 5],
    "enabled": true
  }
}
```

O serviço determina a identidade autorizada e valida a solicitação. A persistência acontece dentro de uma única transação SQLite.

```text
BEGIN IMMEDIATE
    │
    ├── Verificar solicitação duplicada
    ├── Verificar versão da regra
    ├── Persistir regra
    ├── Registrar revisão
    ├── Registrar evento de alteração
    ├── Registrar sincronização pendente
    └── Registrar resultado da solicitação
    │
COMMIT
```

Se qualquer etapa falhar, toda a transação será revertida. A resposta positiva só será enviada após a confirmação do `COMMIT`.

A interface poderá informar que a regra foi salva e aguarda sincronização com o serviço.

O SQLite oferece transações atômicas e permite apenas um escritor simultâneo. A documentação sobre [transações SQLite](https://www.sqlite.org/lang_transaction.html) fundamenta essa estratégia.

A transação SQLite não pode desfazer atomicamente uma alteração já realizada no Windows. Também não manteria uma transação aberta durante a operação administrativa, pois isso aumentaria o tempo de bloqueio do banco.

## Etapa 3 — Reconciliação e confirmação

Após a persistência, o serviço processa a alteração pendente.

```text
Regra persistida
       │
       ▼
Avaliar agenda e modo
       │
       ▼
Calcular política desejada
       │
       ▼
Consultar política existente
       │
       ▼
Comparar diferenças
       │
       ▼
Executar alteração autorizada
       │
       ▼
Consultar novamente o Windows
       │
       ▼
Resultado corresponde ao esperado?
       │
       ├── Sim ──► Registrar confirmação
       │
       └── Não ──► Registrar divergência ou falha
```

O reconciliador compara o estado desejado, derivado das regras, agenda e modo, com o estado observado no Windows. Sua responsabilidade é reduzir divergências entre ambos.

O projeto já possui uma base para isso no `Worker` e no `Reconcile.ps1`. Eu evoluiria essa estrutura para registrar também a confirmação de cada revisão relevante.

Para uma regra em modo Bloqueio e dentro da agenda, uma confirmação exigiria verificar a identidade da regra gerenciada, o caminho do executável, o usuário de destino, a ação esperada, a revisão de origem, o estado da coleção e o resultado observado após a alteração.

Quando aplicável, consultaria a política efetiva respeitando as limitações documentadas em [Get-AppLockerPolicy](https://learn.microsoft.com/en-us/powershell/module/applocker/get-applockerpolicy). Uma política corretamente observada ainda não constitui prova absoluta de que toda tentativa futura de execução será impedida. Essa eficácia precisa de validação comportamental separada.

---

# 6. Máquina de estados das regras

Evitaria concentrar tudo em um único campo como `bool IsActive`. O FGuard possui diferentes dimensões de estado que podem coexistir.

Uma regra pode estar habilitada, persistida, dentro da agenda e ainda assim sem confirmação de aplicação.

## Estado do editor

| Estado | Significado |
|---|---|
| `Draft` | Rascunho em memória |
| `Dirty` | Alterações não salvas |
| `Validating` | Validação em andamento |
| `Saving` | Solicitação enviada |
| `Saved` | Persistência confirmada |
| `Conflict` | Outra alteração detectada |
| `SaveFailed` | Falha de persistência |
| `UnknownOutcome` | Resultado da solicitação desconhecido |

## Estado da agenda

| Estado | Significado |
|---|---|
| `Disabled` | Regra desabilitada |
| `Scheduled` | Aguardando horário |
| `InWindow` | Dentro do horário configurado |
| `InvalidSchedule` | Agenda inválida |

## Estado da política

| Estado | Significado |
|---|---|
| `Pending` | Aguardando reconciliação |
| `Synchronizing` | Reconciliação em andamento |
| `Verified` | Resultado esperado confirmado |
| `RemovalPending` | Remoção solicitada |
| `RemovalVerified` | Ausência confirmada |
| `Failed` | Falha registrada |
| `Diverged` | Estado observado diferente do esperado |
| `Unknown` | Informação insuficiente |
| `Stale` | Confirmação desatualizada |

## Modo operacional

- Simulação.
- Auditoria.
- Bloqueio.
- Desconhecido.

A trava de emergência teria um indicador independente, pois pode coexistir com um modo anteriormente configurado.

| Regra | Agenda | Sincronização | Resultado |
|---|---|---|---|
| Steam | Dentro do horário | Confirmada | Bloqueio verificado |
| Discord | Fora do horário | Confirmada | Sem bloqueio programado agora |
| Spotify | Dentro do horário | Pendente | Aguardando aplicação |
| Jogo.exe | Dentro do horário | Falha | Ver diagnóstico |
| Editor.exe | Desabilitada | Remoção pendente | Bloqueio pode permanecer |
| OutraApp.exe | Dentro do horário | Simulação | Bloqueio previsto |

*Exemplo ilustrativo dos estados propostos.*

Desabilitar uma regra não significa automaticamente que um bloqueio anterior já foi removido. A interface precisa comunicar essa distinção.

---

# 7. Evolução do SQLite

Preservaria as tabelas atuais e introduziria estruturas adicionais conforme necessário.

```text
fguard.db
│
├── rules                    Existente
├── history                  Existente
├── seen_events              Existente
├── state                    Existente
│
├── rule_revisions           Proposta
├── sync_operations          Proposta
├── rule_observations        Proposta
└── processed_requests       Proposta
```

Essas estruturas são conceituais. A quantidade definitiva de tabelas dependeria da análise da migração e da possibilidade de consolidar responsabilidades.

| Estrutura | Responsabilidade |
|---|---|
| `rules` | Configuração desejada atual |
| `rule_revisions` | Versões anteriores e autoria |
| `sync_operations` | Trabalho pendente e tentativas |
| `rule_observations` | Último resultado verificado |
| `processed_requests` | Solicitações já processadas |
| `history` | Histórico de eventos e alterações |

## Versionamento e concorrência otimista

Imagine duas janelas editando a mesma regra.

```text
Janela A carrega a revisão 5
Janela B carrega a revisão 5

Janela A salva → revisão 6
Janela B tenta salvar a revisão 5
```

O serviço detecta a divergência e impede que a segunda janela sobrescreva silenciosamente a primeira alteração. A interface permite recarregar a versão atual para revisar as diferenças.

Isso também impede que uma confirmação referente à revisão 5 seja apresentada como confirmação da revisão 6.

## Idempotência

Imagine que o usuário clique em salvar e a comunicação seja interrompida imediatamente após o banco concluir a gravação. A interface ainda não sabe se a operação funcionou.

Cada solicitação teria um `RequestId` único, associado à identidade do solicitante e ao conteúdo da operação.

```text
Solicitação A → Persistida → Resposta perdida

Solicitação A → Reenviada → Resultado anterior recuperado
```

A reutilização do mesmo identificador com conteúdo diferente seria rejeitada.

## Transactional Outbox

A regra e a necessidade de sincronização seriam persistidas juntas.

```text
Regra salva
    │
    ▼
Computador desliga inesperadamente
    │
    ▼
Serviço reinicia
    │
    ▼
Operação pendente recuperada
    │
    ▼
Estado atual reconciliado
```

O serviço pode recuperar o trabalho após uma falha sem depender de uma fila mantida apenas em memória. Será necessário verificar o Windows após cada tentativa, especialmente quando ocorrer uma interrupção entre a aplicação externa e o registro do resultado.

---

# 8. Tratamento de falhas

A qualidade de uma ferramenta de proteção depende principalmente do comportamento diante de falhas.

| Cenário | Comportamento esperado |
|---|---|
| Serviço desligado | Preservar rascunho e informar indisponibilidade |
| SQLite ocupado | Repetir com limite e espera progressiva |
| SQLite corrompido | Interromper alterações e orientar recuperação |
| Falta de permissão | Informar acesso negado |
| Clique duplo em salvar | Processar uma única solicitação |
| Aplicação fecha durante o salvamento | Consultar o resultado posteriormente |
| Queda de energia após persistência | Recuperar a sincronização pendente |
| Serviço cai após aplicar política | Consultar o estado observado antes de repetir |
| AppLocker indisponível | Registrar incompatibilidade |
| Política alterada externamente | Detectar divergência |
| Executável removido | Informar alvo indisponível |
| Horário do computador alterado | Reavaliar agendas |
| Computador retorna da suspensão | Reconciliar imediatamente |
| Regra excluída | Confirmar remoção da política anterior |
| Emergência acionada | Suspender reconciliação normal e priorizar recuperação |

Falhas transitórias podem receber novas tentativas com espera progressiva. Falhas de autorização, incompatibilidade ou validação exigem tratamento específico. Repetições administrativas infinitas seriam inadequadas.

---

# 9. Como buscar 99,9% de eficácia

É preciso distinguir confiabilidade operacional de eficácia de segurança.

Eu não prometeria 99,9% apenas com base na arquitetura. Essa garantia depende de métricas, testes e evidência operacional. Adotaria princípios de SRE com indicadores e objetivos de nível de serviço, conforme a metodologia do [Google SRE Workbook](https://sre.google/workbook/implementing-slos/).

## Metas iniciais propostas

| Indicador | Meta de engenharia |
|---|---:|
| Persistências válidas concluídas | ≥ 99,9% |
| Disponibilidade do serviço em períodos elegíveis | ≥ 99,9% |
| Sincronizações confirmadas em até 30 segundos | ≥ 99,9% |
| Remoções confirmadas em até 30 segundos | ≥ 99,9% |
| Tempo de resposta de salvamento — P95 | ≤ 500 ms |
| Tempo de resposta de salvamento — P99 | ≤ 2 s |
| Duplicações decorrentes de repetição | 0 toleradas |
| Confirmações falsas de proteção | 0 toleradas |
| Alterações sem autorização | 0 toleradas |
| Perda de regras confirmadas | 0 toleradas |

Esses valores seriam metas iniciais, sujeitas à validação com dados reais.

Em disponibilidade contínua, 99,9% representa aproximadamente 1 minuto e 26 segundos de indisponibilidade por dia, 10 minutos e 5 segundos por semana, 43 minutos e 12 segundos por mês de 30 dias e 8 horas e 45 minutos por ano.

Em operações, significa até uma falha a cada mil solicitações elegíveis. Definiria previamente as operações medidas, incluindo falhas internas, timeouts e indisponibilidades inesperadas. Exclusões precisariam ser explícitas para evitar métricas artificialmente favoráveis.

## Medição da eficácia do bloqueio

```text
                 Execuções indevidas impedidas
Eficácia = ────────────────────────────────────── × 100
            Tentativas que deveriam ser impedidas
```

Também mediria quantas execuções legítimas foram indevidamente bloqueadas. Um sistema que bloqueia tudo pode apresentar uma taxa excelente de impedimento e continuar inutilizável.

Para sustentar uma taxa de sucesso de pelo menos 99,9%, com limite inferior unilateral de confiança de 95%, seriam necessárias aproximadamente **2.995 tentativas independentes, representativas e sem falhas**, sob um modelo binomial. Mesmo esse resultado não garantiria o comportamento em todas as máquinas e configurações futuras.

## Evidência necessária

- Definição formal dos estados confirmados e das operações elegíveis.
- Telemetria local verificável, respeitando privacidade.
- Testes repetíveis em máquinas virtuais.
- Cobertura de diferentes versões e configurações do Windows compatíveis.
- Validação de tentativas permitidas e bloqueadas.
- Medição de falso positivo e falso negativo.
- Revisão periódica de falhas e divergências.

---

# 10. Estratégia de testes

## Testes unitários

- Validação de caminhos.
- Horários iguais.
- Virada de meia-noite.
- Mudança de semana.
- Regras desabilitadas.
- Horário de verão.
- Mudanças no relógio.
- Transições de estado.
- Autorização.
- Conflitos de revisão.

## Testes de integração SQLite

- Transações interrompidas.
- Escritas concorrentes.
- Leituras durante gravações.
- Banco ocupado.
- Banco incompleto ou corrompido.
- Migração de versões anteriores.
- Solicitações duplicadas.
- Recuperação de operações pendentes.

## Testes de comunicação

- Serviço indisponível.
- Cliente desconectado.
- Timeout.
- Mensagem inválida.
- Cliente sem autorização.
- Versão incompatível.
- Reenvio da mesma solicitação.
- Reinicialização durante uma operação.

## Testes de Windows e AppLocker em VM

- Simulação.
- Auditoria.
- Bloqueio.
- Confirmação de política.
- Tentativa real de executar um aplicativo inofensivo.
- Remoção.
- Reinicialização.
- Suspensão e retomada.
- Recuperação independente.

## Testes de resistência

Executaria ciclos prolongados de criação, edição, desativação e exclusão em ambiente isolado, incluindo interrupções intencionais dos componentes. O objetivo seria descobrir condições de corrida, vazamentos de recursos e estados inconsistentes.

---

# 11. Limitações técnicas a considerar

### Bloqueio por caminho

Uma regra baseada exclusivamente no caminho de um executável possui limitações quando o arquivo é movido, copiado ou substituído. Futuramente, avaliaria outros tipos de identidade de aplicativo, como hash e publicador, conforme a compatibilidade do mecanismo escolhido.

### Processos já abertos

O mecanismo atual não garante o encerramento de processos que já estejam em execução quando uma agenda começar. A interface precisa comunicar essa característica.

### Mensagem personalizada

`BlockRule` possui um campo `Message`, mas precisamos confirmar como essa mensagem poderá ser apresentada durante uma tentativa de execução. Persistir o texto é apenas parte dessa funcionalidade.

### Política corporativa

Máquinas administradas por domínio ou MDM podem possuir outras políticas efetivas. O FGuard precisa respeitar essas fronteiras e informar incompatibilidades.

### Integridade do ambiente

Um usuário com privilégios administrativos sobre a máquina possui capacidades que limitam as garantias de uma ferramenta local de controle. Essas condições precisam fazer parte do modelo de ameaças do produto.

---

# 12. Próximo incremento

Eu subdividiria o Incremento 2 em seis entregas menores.

| Etapa | Entrega | Prioridade |
|---|---|---|
| **2.1** | Contratos, autorização e modelo de estados | Crítica |
| **2.2** | Persistência transacional, revisões e idempotência | Crítica |
| **2.3** | Comunicação autenticada entre WPF e Worker | Crítica |
| **2.4** | Reconciliação e confirmação individual | Crítica |
| **2.5** | Listagem, pesquisa e editor de regras | Alta |
| **2.6** | Testes de integração, recuperação e validação em VM | Crítica |

Cada etapa teria critérios de aceite independentes. O botão **Nova regra** seria habilitado para uso normal depois que o caminho seguro de persistência estivesse disponível.

---

# 13. Recomendação final

Eu estabeleceria cinco princípios permanentes para o FGuard.

1. Toda alteração possui autoria e versão.
2. Toda solicitação pode ser repetida com segurança.
3. Toda operação pendente sobrevive à reinicialização.
4. Toda confirmação de proteção possui evidência verificável.
5. Toda alteração administrativa possui recuperação independente.

O diferencial competitivo que eu buscaria seria a **transparência operacional da proteção**. O usuário selecionaria uma regra e consultaria o que ocorreu, quando e em qual revisão.

```text
Regra criada                 14:30:00
Persistência confirmada      14:30:01
Sincronização iniciada       14:30:02
Política verificada          14:30:04
Última confirmação           14:32:19

Revisão                      3
Modo configurado             Bloqueio
Modo confirmado              Bloqueio
Agenda                       Dentro do horário
Estado observado             Política verificada
```

*Exemplo conceitual da experiência futura.*

É essa rastreabilidade que permitiria ao FGuard conquistar confiança, diagnosticar falhas e demonstrar sua confiabilidade com dados.

**Minha primeira entrega técnica seria o Incremento 2.1, dedicado aos contratos de comunicação, autorização e ciclo de vida das regras.** Essa seria a fundação das próximas funcionalidades.

Nenhuma implementação, alteração de arquivo de código, operação administrativa ou modificação no banco foi realizada ao formular esta proposta.
