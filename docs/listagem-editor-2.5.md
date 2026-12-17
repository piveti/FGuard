# Listagem e editor 2.5

A área Regras consulta o serviço pelo pipe autenticado. A listagem é paginada,
filtra pelo proprietário autenticado e aceita pesquisa por nome ou caminho e
filtro de habilitação. A comparação de maiúsculas da função SQLite `lower`
abrange ASCII. Falhas de comunicação e autorização aparecem separadas de listas
vazias. A configuração do SID dedicado segue a documentação 2.3.

O editor trabalha em cópia de `RuleDraft`, valida caminho e horários e permite
descartar alterações. A agenda noturna segue o avaliador existente. A mensagem
é um campo do rascunho e sua entrega durante execução permanece sem confirmação.
A observação descreve configuração local e expira quando o contexto ou a idade
deixam de corresponder.

O servidor anuncia mutações desativadas e continua recusando comandos mutáveis.
A recuperação após encerramento foi adicionada no Incremento 2.6.
Consulte [validação 2.6](validacao-2.6.md). A política de autorização de
produção permanece pendente.

Os testes usam bancos temporários, política explícita de teste e pipe local.
A revisão visual utilizou uma janela WPF isolada com canal simulado. Escalas
de DPI, alto contraste e navegação completa com múltiplos monitores ainda
exigem validação manual.
