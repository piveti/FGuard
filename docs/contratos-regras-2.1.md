
# Contratos de regras — Incremento 2.1

Os contratos em FGuard.Core.Contracts são preparatórios. O transporte, a execução dos comandos e a persistência de revisões ainda não existem.

## Solicitações

A versão 1 usa RequestId não vazio e RuleId GUID. Edição, exclusão e habilitação exigem revisão esperada positiva. O rascunho contém somente nome, caminho, horários, dias, mensagem e habilitação. Não contém SID. A validação estrutural limita tamanhos e rejeita dias repetidos e horários iguais. O serviço deverá repetir a validação e usar TargetValidator no ambiente real.

Persisted confirma somente armazenamento. Conflict indica revisão divergente, Rejected rejeição de negócio, Unauthorized ausência de autorização, InvalidRequest entrada inválida, UnsupportedVersion versão incompatível e NotFound ausência. UnknownOutcome indica resultado desconhecido. Timeout ou cancelamento após envio não prova rollback. Consulte o resultado pelo RequestId.

Na etapa 2.2, associar RequestId à identidade autenticada e ao conteúdo canônico. Repetição equivalente recupera o resultado, conteúdo diferente com o mesmo identificador é rejeitado. A persistência dessa associação e da revisão permanece pendente. Não há garantia de execução exatamente uma vez ou transação atômica entre SQLite e Windows.

## Autorização

A política de autocontrole versus controle administrativo permanece uma decisão de produto. Sem política explícita, RuleAuthorization nega operações. O proprietário de uma regra existente deve ser obtido pelo servidor. O SID do solicitante vem de contexto Windows autenticado. O provedor de impersonação retorna ausência de identidade fora de impersonação. Nenhum transporte está conectado a ele.

## Contrato futuro do Named Pipe

Restringir a ACL aos participantes necessários, impedir clientes remotos e identificar o cliente pelo token Windows autenticado. Autorizar cada operação e consulta de resultado, incluindo acesso ao recurso e ao resultado anterior. Verificar a identidade do servidor no cliente. Definir limite de bytes, tempo máximo de leitura e escrita, cancelamento e rejeição de versões desconhecidas. Nunca confiar em SID enviado na mensagem. Impersonação deve ser limitada ao trecho necessário e revertida com segurança. Esses controles deverão ser implementados e testados na etapa de transporte.

## Estados

Editor, agenda, modo, emergência e observação de política são dimensões independentes. Saved exige persistência confirmada. A observação começa desconhecida. Uma futura confirmação precisa corresponder à revisão, ao modo e à janela de agenda, além de estar dentro do prazo de validade. Uma observação antiga não confirma uma revisão nova. Simulação e auditoria não comprovam bloqueio. A função de avaliação de evidência apenas verifica correspondência e idade, sem consultar o Windows.
