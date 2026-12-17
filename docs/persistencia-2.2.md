
# Persistência 2.2 — migração e recuperação

Antes de habilitar o novo armazenamento, pare os escritores pelo procedimento operacional autorizado e faça backup consistente do SQLite com ferramenta de backup SQLite ou snapshot com conexões encerradas. Em WAL, copiar apenas fguard.db com escritores ativos pode perder dados. Guarde o backup protegido e teste a restauração em ambiente isolado. A migração é explícita, transacional e preserva rules e history. IDs legados precisam ser GUIDs válidos e únicos. Uma falha aborta a migração. Para recuperar, use o backup consistente com os componentes parados, preservando permissões. Não execute migração automaticamente em bancos de produção.

A outbox mantém cada revisão e seus snapshots anterior e novo, inclusive exclusões. Nenhuma revisão é descartada por coalescência. O futuro consumidor poderá agrupar trabalho após verificar o estado observado e preservar remoções necessárias. A execução no Windows permanece pendente.

## Ativação e limites

RuleCommandStore.Migrate deve ser chamado explicitamente após backup e antes de aceitar comandos. O armazenamento mantém rules como projeção de compatibilidade para leitura pelo Worker. Escritores legados de regras devem ser retirados de uso antes da ativação, pois não atualizam revisões ou outbox. O Worker ainda não consome a outbox. A versão 2.2 não conecta o editor nem executa políticas Windows.

A consulta de resultados é limitada ao solicitante autenticado e à política fornecida pelo host. Sem resultado registrado, retorna UnknownOutcome. A validação do alvo usa TargetValidator por padrão. Os testes substituem essa validação por uma função controlada.
