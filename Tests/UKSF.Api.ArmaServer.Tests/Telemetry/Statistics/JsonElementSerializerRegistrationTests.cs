using System;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using UKSF.Api.ArmaServer;
using MongoDB.Bson.Serialization.Serializers;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class JsonElementSerializerRegistrationTests
{
    [Fact]
    public void Repeated_startup_registration_keeps_the_expected_JsonElement_serializer()
    {
        var services = new ServiceCollection();
        services.AddUksfArmaServer();
        services.AddUksfArmaServer();

        BsonSerializer.LookupSerializer<JsonElement>().Should().BeOfType<JsonElementBsonSerializer>();
        var register = Registration();
        register.Should().NotBeNull("repeated registration is idempotent only for JsonElementBsonSerializer");
        var registry = new BsonSerializerRegistry();
        Invoke(register, serializer => registry.TryRegisterSerializer(typeof(JsonElement), serializer));
        Invoke(register, serializer => registry.TryRegisterSerializer(typeof(JsonElement), serializer));
        registry.GetSerializer<JsonElement>().Should().BeOfType<JsonElementBsonSerializer>();
    }

    [Fact]
    public void A_different_JsonElement_serializer_fails_startup_with_the_conflict()
    {
        var register = Registration();
        register.Should().NotBeNull("startup must reject a conflicting JsonElement serializer instead of keeping the one already registered");
        var registry = new BsonSerializerRegistry();
        registry.RegisterSerializer(typeof(JsonElement), new OtherJsonSerializer());

        var act = () => Invoke(register, serializer => registry.TryRegisterSerializer(typeof(JsonElement), serializer));

        act.Should().Throw<BsonSerializationException>().WithMessage("*conflict*different serializer*");
    }

    private static MethodInfo Registration() =>
        typeof(JsonElementBsonSerializer).Assembly.GetType("UKSF.Api.ArmaServer.Models.Persistence.JsonElementSerializerRegistration")
                                         ?.GetMethod("Register", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

    private static void Invoke(MethodInfo register, Func<JsonElementBsonSerializer, bool> apply)
    {
        try
        {
            register.Invoke(null, [apply]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private sealed class OtherJsonSerializer : SerializerBase<JsonElement>;
}
