using Confluent.Kafka;
using System.Text.Json;

namespace AnalyticService.Services
{
    public class KafkaConsumerWorker : BackgroundService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<KafkaConsumerWorker> _logger;
        private readonly string _topic = "transactions";
        private readonly string _groupId = "analytics-group";

        public KafkaConsumerWorker(IConfiguration configuration, ILogger<KafkaConsumerWorker> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var config = new ConsumerConfig
            {
                BootstrapServers = _configuration["Kafka:BootstrapServers"],
                GroupId = _groupId,
                AutoOffsetReset = AutoOffsetReset.Earliest,
                EnableAutoCommit = false
            };

            using var consumer = new ConsumerBuilder<string, string>(config).Build();

            // Подписываемся
            consumer.Subscribe(_topic);
            _logger.LogInformation("Kafka Consumer запущен и слушает топик {Topic}", _topic);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var consumeResult = consumer.Consume(stoppingToken);

                    _logger.LogInformation("Получено событие: Key = {Key}, Value = {Value}",
                        consumeResult.Message.Key, consumeResult.Message.Value);

                    // Имитация обработки (записи в ClickHouse)
                    await Task.Delay(100, stoppingToken);

                    consumer.Commit(consumeResult);
                }
                catch (ConsumeException ex) when (ex.Error.Code == ErrorCode.UnknownTopicOrPart)
                {
                    // Если топик еще не создан (или Kafka моргнула), мы НЕ падаем, 
                    // а просто ждем 5 секунд и пробуем снова.
                    _logger.LogWarning("Топик еще не готов или недоступен. Ждем 5 секунд...");
                    await Task.Delay(5000, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    // Корректное завершение при остановке приложения
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Критическая ошибка при чтении из Kafka");
                    await Task.Delay(5000, stoppingToken); // Даем передохнуть перед следующей попыткой
                }
            }

            consumer.Close();
        }
    }
}