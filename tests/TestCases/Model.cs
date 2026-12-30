using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace TestCases
{
    /// <summary>The message WhyNull must produce. Without this attribute the scenario must behave the same in both builds.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class ExpectAttribute : Attribute
    {
        public ExpectAttribute(string message) => Message = message;
        public string Message { get; }
    }

    [AttributeUsage(AttributeTargets.All)]
    internal sealed class WhyNullIgnoreAttribute : Attribute { }

    public class Order
    {
        public Customer Customer { get; set; }
        public List<Item> Items { get; set; }
        public Item[] ItemArray { get; set; }
        public Item First;
        public object Boxed;
        public Dictionary<string, Customer> ByName { get; set; }
        public event Action Changed;
        public void Raise() => Changed();
        public int Count { get; set; }
        public int CountField;
        public Point Position;
        public Order Next { get; set; }
    }

    public class Customer
    {
        public Address Address { get; set; }
        public Address GetAddress() => Address;
        public Address FindAddress(string kind, int number) => Address;
        public Task<Address> GetAddressAsync() => Task.FromResult(Address);
        public virtual string Name { get; set; }
        public void Save(object value, object other = null) { }
        public Func<string, string> Format;
        public IDisposable Open() => null;
    }

    public class Address
    {
        public string City { get; set; }
        public string Street;
    }

    public class Item
    {
        public string Name { get; set; }
        public Customer Owner { get; set; }
    }

    public struct Point
    {
        public int X;
        public Customer Owner;
        public Customer OwnerProperty => Owner;
    }

    public static class Extensions
    {
        public static Customer FindOwner(this Order order) => order.Customer;
        public static bool IsMissing(this string text) => text == null;
    }
}
