# Contrato de cobrança Vodown

Todos os endpoints de conta exigem Bearer JWT Supabase validado. O modo padrão é Stripe **test**; produção exige `Stripe:Mode=live` e credenciais live separadas. Modo, chave, preços, objetos consultados e eventos devem corresponder ao mesmo ambiente. Retorno do Checkout nunca concede PRO por si só.

| Método / caminho | Entrada | Resultado |
|---|---|---|
| GET `/v1/billing/plans` | Público | `available`, `testMode`, `prices` com `interval`, `currency`, `amountMinor` |
| POST `/v1/billing/checkout` | `{ "plan": "monthly" \| "annual" \| "lifetime" }`, `Idempotency-Key: UUID` | `id`, URL HTTPS Stripe, `expiresAt` |
| POST `/v1/billing/portal` | `Idempotency-Key: UUID` | URL de gestão da conta autenticada |
| POST `/v1/billing/reconcile` | Sem corpo | Consulta Stripe e retorna as permissões atuais |
| POST `/v1/billing/webhook` | Corpo bruto Stripe, `Stripe-Signature` | `{received:true,processed:boolean}` |

Erros usam ProblemDetails: 400 entrada/assinatura inválida; 401 sem sessão válida; 403 membro não autorizado; 409 conta já possui PRO ou não tem cadastro de cobrança; 503 dependência indisponível/configuração incompleta. Em falha temporária, refaça um checkout com a mesma Idempotency-Key. Não envie customerId, userId, preço ou URL de retorno: o servidor determina esses valores.

Catálogo acordado: EUR 5 mensal, EUR 25 anual e EUR 100 compra única para os recursos PRO. Compra única é licença do Vodown e não modifica direitos sobre os cursos. Reembolso ou contestação revoga a licença; o estado é reconciliado novamente quando Stripe informar mudança.

Uma transação PostgreSQL com advisory lock por usuário serializa checkout e webhook entre instâncias da API. Sessões abertas são reutilizadas; ao trocar de plano, a sessão anterior é expirada. O identificador de cada evento é único e salvo atomicamente com o estado reconciliado. Eventos atrasados consultam o Stripe atual, sem reaplicar snapshots antigos.

Os únicos dados enviados a Stripe automaticamente para criar o cliente são um UUID interno em metadata. O cliente fornece seus próprios dados de cobrança no Checkout hospedado.

Fontes do adaptador: SDK oficial Stripe.net, documentação de Checkout Sessions, Billing Portal, Subscription Items e Payment Intents. Brief público Orbit confirmou o endpoint de portal. A simulação local usa um subconjunto desses contratos; não implica homologação de todos os comportamentos Stripe.

Antes de habilitar produção: provisionar banco e Supabase exclusivos, domínio HTTPS, preços e configuração de portal live e endpoint público de webhook com segredo próprio; executar migrations e homologar assinatura, compra única, pagamentos pendentes, cancelamento, reembolso e disputa. O catálogo live deve corresponder aos valores acima. A configuração por si só não comprova uma transação real nem autoriza misturar dados de teste com produção.

GET `/v1/billing/summary` exige autenticação, reconcilia o estado e retorna `hasCustomer`, `hasLifetime`, `pendingPayment` e a assinatura com intervalo, status do provedor, fim do período e cancelamento agendado. A interface mantém o portal acessível quando o usuário tem cadastro de cobrança, incluindo inadimplência e assinatura incompleta. Pagamentos únicos em processamento bloqueiam novo checkout.

Para assinaturas ativas, o pagamento da última fatura deve estar válido. Reembolso, inclusive parcial, ou disputa aberta desse pagamento suspende o PRO. Disputa ganha permite recuperação após reconciliação. Faturas pagas com valor zero são aceitas. Estados ou meios de pagamento sem confirmação suportada não concedem acesso automaticamente.

A API executa reconciliação periódica dos clientes, em lotes de 100, com escopos e transações independentes. `Billing:ReconciliationEnabled` controla a rotina, habilitada por padrão, e `Billing:ReconciliationMinutes` define o intervalo, padrão 60 e mínimo 5 minutos. Falhas são registradas em nível Error e tentadas novamente na próxima varredura. O deploy deve encaminhar esses logs ao monitoramento operacional.

Validação desta entrega: testes locais incluem SDK Stripe com respostas HTTP simuladas e PostgreSQL descartável, cobrindo persistência de acesso e revogação/recuperação. O teste externo `StripeSandboxTests` continua opt-in e exige chave `sk_test_`, segredo de webhook e banco local isolado. Sem esses recursos, não é possível afirmar que Checkout hospedado, entrega real de webhooks ou transações no Sandbox foram homologados.
