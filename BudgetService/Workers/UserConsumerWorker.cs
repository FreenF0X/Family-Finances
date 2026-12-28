using Confluent.Kafka;
using DataAccess;
using Domain.Models;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace BudgetService.Services
{
    public class UserConsumerWorker : BackgroundService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<UserConsumerWorker> _logger;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly string _topic = "createdUsers";
        private readonly string _groupId = "budget-users-group";

        public UserConsumerWorker(
            IConfiguration configuration,
            ILogger<UserConsumerWorker> logger,
            IServiceScopeFactory scopeFactory)
        {
            _configuration = configuration;
            _logger = logger;
            _scopeFactory = scopeFactory;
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
            consumer.Subscribe(_topic);
            _logger.LogInformation("UserConsumer запущен, слушает топик {Topic}", _topic);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var result = consumer.Consume(stoppingToken);
                    var payload = JsonSerializer.Deserialize<UserRegisteredEvent>(result.Message.Value);

                    if (payload != null)
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();

                        // Идемпотентность: если пользователь уже есть — пропускаем
                        if (!await db.Users.AnyAsync(u => u.Id == payload.UserId, stoppingToken))
                        {
                            db.Users.Add(new AppUser
                            {
                                Id = payload.UserId,
                                DisplayName = payload.Login,
                                CreatedAt = DateTime.UtcNow
                            });
                            await db.SaveChangesAsync(stoppingToken);
                            _logger.LogInformation("Пользователь {Login} ({UserId}) добавлен в BudgetService", payload.Login, payload.UserId);
                        }
                    }

                    consumer.Commit(result);
                }
                catch (ConsumeException ex) when (ex.Error.Code == ErrorCode.UnknownTopicOrPart)
                {
                    _logger.LogWarning("Топик users еще не готов, ждем 5 секунд...");
                    await Task.Delay(5000, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Ошибка при обработке события пользователя");
                    await Task.Delay(5000, stoppingToken);
                }
            }

            consumer.Close();
        }

        private record UserRegisteredEvent(Guid UserId, string Login);
    }
}