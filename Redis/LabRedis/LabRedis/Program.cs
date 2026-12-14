using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<ApplicationContext>(options =>
    options.UseSqlite("Data Source=autosalon.db"));

string redisConnection = "192.168.1.69:6379";
builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = redisConnection;
    options.InstanceName = "ivan_autosalon_";
});

builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConnection));
builder.Services.AddScoped<CarService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationContext>();
    db.Database.EnsureCreated();
    if (!db.Cars.Any())
    {
        db.Cars.Add(new Car { Brand = "Toyota", Model = "Camry", Year = 2023, Price = 3500000 });
        db.SaveChanges();
    }
}

app.MapGet("/cars/{id:int}", async (int id, CarService service) =>
{
    var car = await service.GetCar(id);
    return car is not null ? Results.Ok(car) : Results.NotFound("Автомобиль не найден");
});

app.MapPost("/cars", async (Car car, CarService service) =>
{
    var created = await service.CreateCar(car);
    return Results.Created($"/cars/{created.Id}", created);
});

app.MapPut("/cars/{id:int}", async (int id, Car updatedCar, CarService service) =>
{
    var car = await service.UpdateCar(id, updatedCar);
    return car is not null ? Results.Ok(car) : Results.NotFound("Автомобиль не найден");
});

app.MapDelete("/cars/{id:int}", async (int id, CarService service) =>
{
    var deleted = await service.DeleteCar(id);
    return deleted ? Results.Ok($"Автомобиль {id} удален") : Results.NotFound("Автомобиль не найден");
});

app.MapGet("/cache", async (IConnectionMultiplexer redis) =>
{
    var server = redis.GetServer(redis.GetEndPoints().First());
    var db = redis.GetDatabase();
    var result = new Dictionary<string, object>();

    foreach (var key in server.Keys())
    {
        var hashEntries = await db.HashGetAllAsync(key);
        result[key.ToString()] = hashEntries.ToDictionary(x => x.Name.ToString(), x => x.Value.ToString());
    }
    return Results.Ok(result);
});

app.Run();

public class Car
{
    public int Id { get; set; }
    public string Brand { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public int Year { get; set; }
    public decimal Price { get; set; }
}

public class ApplicationContext : DbContext
{
    public DbSet<Car> Cars { get; set; } = null!;
    public ApplicationContext(DbContextOptions<ApplicationContext> options) : base(options) { }
}

public class CarService
{
    private readonly ApplicationContext db;
    private readonly IDistributedCache cache;

    public CarService(ApplicationContext context, IDistributedCache distributedCache)
    {
        db = context;
        cache = distributedCache;
    }

    public async Task<Car?> GetCar(int id)
    {
        Car? car = null;
        var carString = await cache.GetStringAsync(id.ToString());

        if (carString != null)
        {
            car = JsonSerializer.Deserialize<Car>(carString);
        }

        if (car == null)
        {
            car = await db.Cars.FindAsync(id);
            if (car != null)
            {
                Console.WriteLine($"{car.Brand} {car.Model} извлечен из базы данных");
                carString = JsonSerializer.Serialize(car);
                await cache.SetStringAsync(car.Id.ToString(), carString, new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
                });
            }
        }
        else
        {
            Console.WriteLine($"{car.Brand} {car.Model} извлечен из кэша");
        }

        return car;
    }

    public async Task<Car> CreateCar(Car car)
    {
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        return car;
    }

    public async Task<Car?> UpdateCar(int id, Car updatedCar)
    {
        var car = await db.Cars.FindAsync(id);
        if (car == null) return null;

        car.Brand = updatedCar.Brand;
        car.Model = updatedCar.Model;
        car.Year = updatedCar.Year;
        car.Price = updatedCar.Price;

        await db.SaveChangesAsync();

        var carString = JsonSerializer.Serialize(car);
        await cache.SetStringAsync(car.Id.ToString(), carString, new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
        });
        Console.WriteLine($"Кэш для {car.Brand} {car.Model} перезаписан");

        return car;
    }

    public async Task<bool> DeleteCar(int id)
    {
        var car = await db.Cars.FindAsync(id);
        if (car == null) return false;

        db.Cars.Remove(car);
        await db.SaveChangesAsync();

        await cache.RemoveAsync(id.ToString());
        Console.WriteLine($"Запись {id} удалена из БД и кэша");

        return true;
    }
}
