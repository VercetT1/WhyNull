using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TestCases
{
    /// <summary>
    /// Every public method is one scenario. It returns a result or throws, and writes side effects to the log.
    /// </summary>
    public class Scenarios
    {
        private readonly List<string> _log;
        private Customer _customer;
        private static Customer s_customer;
        private Order[] _orders;

        public Scenarios(List<string> log) => _log = log;

        private T Log<T>(T value, string text) { _log.Add(text); return value; }
        /// <summary>A second use of a variable, so that the Release compiler does not optimize the variable away.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Use<T>(ref T value) { }

        private Customer NoCustomer() { _log.Add("NoCustomer"); return null; }
        private static Order OrderWithoutAddress() => new Order { Customer = new Customer() };
        private static Order FullOrder() => new Order
        {
            Customer = new Customer { Name = "Dana", Address = new Address { City = "Haifa", Street = "Herzl" } },
            Items = new List<Item> { new Item { Name = "a" }, null, new Item { Name = "c" } },
            ItemArray = new[] { new Item { Name = "a" }, null },
            ByName = new Dictionary<string, Customer> { ["x"] = null },
        };

        // ------------------------------------------------------------ chains

        [Expect("order.Customer.Address was null when reading City")]
        public object Chain_middle()
        {
            var order = OrderWithoutAddress(); Use(ref order);
            return order.Customer.Address.City.ToUpper();
        }

        [Expect("order was null when reading Customer")]
        public object Chain_start()
        {
            Order order = null; Use(ref order);
            return order.Customer.Address.City.ToUpper();
        }

        [Expect("order.Customer.Address.City was null when calling ToUpper()")]
        public object Chain_end()
        {
            var order = new Order { Customer = new Customer { Address = new Address() } }; Use(ref order);
            return order.Customer.Address.City.ToUpper();
        }

        public object Chain_ok() => FullOrder().Customer.Address.City.ToUpper();

        [Expect("order was null when reading Customer")]
        public object Parameter() => ReadCustomer(null);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object ReadCustomer(Order order) => order.Customer;

        [Expect("order.Customer.GetAddress() was null when reading City")]
        public object Method_result()
        {
            var order = OrderWithoutAddress(); Use(ref order);
            return order.Customer.GetAddress().City;
        }

        [Expect("order.Customer.FindAddress(...) was null when reading City")]
        public object Method_result_with_arguments()
        {
            var order = OrderWithoutAddress(); Use(ref order);
            return order.Customer.FindAddress("home", _log.Count).City;
        }

        [Expect("NoCustomer() was null when reading Name")]
        public object Own_method_result() => NoCustomer().Name;

        [Expect("order.FindOwner() was null when reading Name")]
        public object Extension_method()
        {
            var order = new Order(); Use(ref order);
            return order.FindOwner().Name;
        }

        [Expect("order.Items.FirstOrDefault() was null when reading Name")]
        public object Linq_result()
        {
            var order = new Order { Items = new List<Item>() }; Use(ref order);
            return order.Items.FirstOrDefault().Name;
        }

        // ------------------------------------------------------------ fields and statics

        [Expect("_customer was null when reading Name")]
        public object Own_field() => _customer.Name;

        [Expect("s_customer was null when reading Name")]
        public object Static_field() => s_customer.Name;

        [Expect("order.First was null when reading Name")]
        public object Public_field()
        {
            var order = new Order(); Use(ref order);
            return order.First.Name;
        }

        [Expect("order was null when reading First")]
        public object Field_read()
        {
            Order order = null; Use(ref order);
            return order.First;
        }

        [Expect("order was null when setting First")]
        public object Field_write()
        {
            Order order = null; Use(ref order);
            order.First = Log(new Item(), "value evaluated");
            return order;
        }

        [Expect("order was null when setting Customer")]
        public object Property_write()
        {
            Order order = null; Use(ref order);
            order.Customer = Log(new Customer(), "value evaluated");
            return order;
        }

        [Expect("order was null when reading Count")]
        public object Property_increment()
        {
            Order order = null; Use(ref order);
            order.Count++;
            return order;
        }

        [Expect("order was null when reading CountField")]
        public object Field_increment()
        {
            Order order = null; Use(ref order);
            order.CountField += 5;
            return order;
        }

        [Expect("order.Position.Owner was null when reading Name")]
        public object Struct_field()
        {
            var order = new Order(); Use(ref order);
            return order.Position.Owner.Name;
        }

        [Expect("order was null when reading Position")]
        public object Struct_field_of_null()
        {
            Order order = null; Use(ref order);
            return order.Position.X;
        }

        [Expect("point.OwnerProperty was null when reading Name")]
        public object Struct_property()
        {
            var point = new Point(); Use(ref point);
            return point.OwnerProperty.Name;
        }

        // ------------------------------------------------------------ order of side effects

        [Expect("customer was null when calling Save()")]
        public object Arguments_run_first()
        {
            Customer customer = null; Use(ref customer);
            customer.Save(Log("invoice", "invoice created"));
            return "unreachable";
        }

        public object Argument_exception_wins()
        {
            Customer customer = null; Use(ref customer);
            customer.Save(Fail());
            return "unreachable";
        }
        private static object Fail() => throw new InvalidOperationException("argument failed");

        [Expect("NoCustomer() was null when calling Save()")]
        public object Target_then_arguments_then_failure()
        {
            NoCustomer().Save(Log(1, "first"), Log(2, "second"));
            return "unreachable";
        }

        [Expect("inner was null when reading Name")]
        public object Nested_argument_is_null()
        {
            Customer outer = null, inner = null; Use(ref outer);
            outer.Save(inner.Name);
            return "unreachable";
        }

        [Expect("outer was null when calling Save()")]
        public object Nested_calls()
        {
            Customer outer = null; Use(ref outer);
            var inner = new Customer { Name = "x" }; Use(ref inner);
            outer.Save(inner.FindAddress(Log("a", "a"), Log(1, "b")), Log(inner, "c").FindAddress("z", Log(3, "d")));
            return "unreachable";
        }

        [Expect("customer was null when calling Save()")]
        public object Variable_replaced_by_its_own_argument()
        {
            Customer customer = null; Use(ref customer);
            customer.Save(customer = new Customer());
            return "unreachable";
        }

        public object Variable_nulled_by_its_own_argument()
        {
            var customer = new Customer(); Use(ref customer);
            customer.Save(customer = null);
            return "ok";
        }

        // ------------------------------------------------------------ indexers and arrays

        [Expect("order.Items was null when reading an item")]
        public object List_is_null()
        {
            var order = new Order(); Use(ref order);
            return order.Items[0];
        }

        [Expect("order.Items[1] was null when reading Name")]
        public object List_item_is_null()
        {
            var order = FullOrder(); Use(ref order);
            return order.Items[1].Name;
        }

        [Expect("order.ByName[\"x\"] was null when reading Name")]
        public object Dictionary_item_is_null()
        {
            var order = FullOrder(); Use(ref order);
            return order.ByName["x"].Name;
        }

        [Expect("order.ItemArray[1] was null when reading Name")]
        public object Array_item_is_null()
        {
            var order = FullOrder(); Use(ref order);
            return order.ItemArray[1].Name;
        }

        [Expect("numbers was null when reading an item")]
        public object Array_read()
        {
            int[] numbers = null; Use(ref numbers);
            return numbers[Log(3, "index evaluated")];
        }

        [Expect("numbers was null when setting an item")]
        public object Array_write()
        {
            int[] numbers = null; Use(ref numbers);
            numbers[Log(3, "index")] = Log(4, "value");
            return numbers;
        }

        [Expect("numbers was null when reading Length")]
        public object Array_length()
        {
            int[] numbers = null; Use(ref numbers);
            return numbers.Length;
        }

        [Expect("grid was null when reading an item")]
        public object Grid_read()
        {
            int[,] grid = null; Use(ref grid);
            return grid[1, 2];
        }

        [Expect("grid[1, 0] was null when reading Name")]
        public object Grid_item_is_null()
        {
            var grid = new Item[2, 2]; Use(ref grid);
            return grid[1, 0].Name;
        }

        public object Index_out_of_range()
        {
            var numbers = new int[2]; Use(ref numbers);
            return numbers[_log.Count + 5];
        }

        [Expect("_orders[i].Customer was null when reading Name")]
        public object Array_in_loop()
        {
            _orders = new[] { FullOrder(), new Order() };
            var text = "";
            for (var i = 0; i < _orders.Length; i++)
                text += _orders[i].Customer.Name;
            return text;
        }

        // ------------------------------------------------------------ foreach, delegates, conversions

        [Expect("items was null when enumerating it")]
        public object Foreach_over_null()
        {
            List<Item> items = null; Use(ref items);
            foreach (var item in items)
                _log.Add(item.Name);
            return "done";
        }

        [Expect("item was null when reading Name")]
        public object Foreach_item_is_null()
        {
            foreach (var item in FullOrder().Items)
                _log.Add(item.Name);
            return "done";
        }

        [Expect("customer.Format was null when invoking it")]
        public object Delegate_is_null()
        {
            var customer = new Customer(); Use(ref customer);
            return customer.Format("x");
        }

        [Expect("Changed was null when invoking it")]
        public object Event_without_handlers()
        {
            new Order().Raise();
            return "done";
        }

        [Expect("order was null when subscribing to Changed")]
        public object Event_subscribe()
        {
            Order order = null; Use(ref order);
            order.Changed += () => { };
            return "done";
        }

        [Expect("order.Boxed was null when converting it to int")]
        public object Unboxing_null()
        {
            var order = new Order(); Use(ref order);
            return (int)order.Boxed + 1;
        }

        public object Unboxing_null_to_nullable()
        {
            var order = new Order(); Use(ref order);
            return ((int?)order.Boxed).HasValue;
        }

        public object Wrong_cast()
        {
            object text = "text"; Use(ref text);
            return (int)text;
        }

        [Expect("(value as Customer) was null when reading Name")]
        public object As_cast()
        {
            object value = "text"; Use(ref value);
            return (value as Customer).Name;
        }

        // ------------------------------------------------------------ null that is allowed

        public object Null_conditional()
        {
            Order order = null; Use(ref order);
            return order?.Customer?.Address?.City ?? "none";
        }

        [Expect("A value of type Address was null when reading City")]
        public object Null_conditional_then_dot()
        {
            var order = OrderWithoutAddress(); Use(ref order);
            return (order.Customer?.Address).City;
        }

        public object Null_passed_along()
        {
            string text = null; Use(ref text);
            return text.IsMissing() + "|" + string.Concat(text, "x") + "|" + (text == null);
        }

        public object Coalesce_with_new()
        {
            Customer customer = null; Use(ref customer);
            return (customer ?? new Customer { Name = "default" }).Name;
        }

        [Expect("A value of type Customer was null when reading Name")]
        public object Coalesce_both_null()
        {
            Customer a = null, b = null; Use(ref a);
            return (a ?? b).Name;
        }

        [Expect("A value of type Customer was null when calling Save()")]
        public object Conditional_target_with_arguments()
        {
            Customer a = null, b = new Customer(); Use(ref a);
            (_log.Count == 0 ? a : b).Save(Log(1, "argument"));
            return "unreachable";
        }

        [Expect("customer was null when calling Save()")]
        public object Conditional_argument()
        {
            Customer customer = null; Use(ref customer);
            customer.Save(_log.Count == 0 ? Log("yes", "yes") : Log("no", "no"));
            return "unreachable";
        }

        // ------------------------------------------------------------ exceptions

        public object Caught_by_type()
        {
            Order order = null; Use(ref order);
            try { return order.Customer; }
            catch (NullReferenceException) { return "caught"; }
        }

        public object Caught_with_filter_and_finally()
        {
            Order order = null; Use(ref order);
            try
            {
                try { return order.Customer.Name; }
                finally { _log.Add("finally"); }
            }
            catch (Exception ex) when (Log(ex is NullReferenceException, "filter"))
            {
                return ex.GetType().FullName + ex.HResult;
            }
        }

        [Expect("order was null when reading Customer")]
        public object Rethrown()
        {
            Order order = null; Use(ref order);
            try { return order.Customer; }
            catch { _log.Add("rethrow"); throw; }
        }

        [Expect("order.Customer was null when reading Name")]
        public object Inside_using_and_lock()
        {
            var order = new Order(); Use(ref order);
            using (new Closer(_log))
            {
                lock (_log)
                    return order.Customer.Name;
            }
        }

        private sealed class Closer : IDisposable
        {
            private readonly List<string> _log;
            public Closer(List<string> log) => _log = log;
            public void Dispose() => _log.Add("disposed");
        }

        // ------------------------------------------------------------ lambdas, local functions, iterators

        [Expect("order.Customer was null when reading Name")]
        public object Lambda_with_captured_variable()
        {
            var order = new Order(); Use(ref order);
            Func<string> read = () => order.Customer.Name;
            order = Log(order, "changed");
            return read();
        }

        [Expect("_customer was null when reading Name")]
        public object Lambda_with_captured_this()
        {
            var extra = "x";
            Func<string> read = () => _customer.Name + extra;
            return read();
        }

        [Expect("o.Customer was null when reading Name")]
        public object Lambda_parameter() =>
            new[] { new Order() }.Select(o => o.Customer.Name).ToList();

        [Expect("order.Customer was null when reading Name")]
        public object Local_function()
        {
            var order = new Order(); Use(ref order);
            return Read();
            string Read() => order.Customer.Name;
        }

        [Expect("Find() was null when reading Name")]
        public object Local_function_result()
        {
            return Find().Name;
            static Customer Find() => null;
        }

        [Expect("order.Customer was null when reading Name")]
        public object Iterator() => string.Join(",", Names(new[] { FullOrder(), new Order() }));

        private IEnumerable<string> Names(IEnumerable<Order> orders)
        {
            foreach (var order in orders)
            {
                _log.Add("before");
                yield return order.Customer.Name;
                _log.Add("after");
            }
        }

        // ------------------------------------------------------------ async

        [Expect("order.Customer was null when reading Name")]
        public object Async_variable() => Run(async () => await AsyncVariable(new Order()));

        private async Task<string> AsyncVariable(Order order)
        {
            await Task.Yield();
            _log.Add("resumed");
            return order.Customer.Name;
        }

        [Expect("(await customer.GetAddressAsync()) was null when reading City")]
        public object Async_result() => Run(async () => await AsyncResult(new Customer()));

        private static async Task<string> AsyncResult(Customer customer) =>
            (await customer.GetAddressAsync()).City;

        [Expect("address was null when reading City")]
        public object Async_result_in_variable() => Run(async () => await AsyncResultInVariable(new Customer()));

        private async Task<string> AsyncResultInVariable(Customer customer)
        {
            var address = await customer.GetAddressAsync(); Use(ref address);
            await Task.Yield();
            _log.Add("resumed");
            return address.City;
        }

        [Expect("task was null when awaiting it")]
        public object Async_null_task() => Run(async () =>
        {
            Task<string> task = null; Use(ref task);
            return await task;
        });

        public object Async_ok() => Run(async () =>
        {
            var total = ""; Use(ref total);
            for (var i = 0; i < 3; i++)
            {
                await Task.Delay(1);
                total += (await FullOrder().Customer.GetAddressAsync()).City + i;
            }
            return total;
        });

        private static object Run(Func<Task<string>> action) => action().GetAwaiter().GetResult();

        // ------------------------------------------------------------ generics

        public object Generic_reference() => Describe<Customer>(null);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Describe<T>(T item) => item.ToString();

        public object Generic_value() => Describe(5);

        [Expect("box.Value was null when reading Name")]
        public object Generic_owner()
        {
            var box = new Box<Customer>(); Use(ref box);
            return box.Value.Name;
        }

        [Expect("box was null when reading Value")]
        public object Generic_field_owner()
        {
            Box<int> box = null; Use(ref box);
            return box.Value;
        }

        public class Box<T> { public T Value; }

        // ------------------------------------------------------------ whole algorithms that must not change

        public object Control_flow()
        {
            var text = new StringBuilder();
            for (var i = 0; i < 40; i++)
            {
                if (i % 7 == 0) continue;
                switch (i % 5)
                {
                    case 0: text.Append(i); break;
                    case 1: text.Append(FullOrder().Customer.Name[i % 4]); break;
                    case 2: goto case 0;
                    case 3: text.Append(i > 20 ? FullOrder().Customer.Address.City : FullOrder().Customer.Name); break;
                    default: text.Append(FullOrder().Items.Where(x => x != null).Select(x => x.Name).Aggregate((a, b) => a + b)); break;
                }
            }
            return text.ToString();
        }

        public object Pattern_matching()
        {
            var results = new List<object>();
            foreach (var value in new object[] { null, 5, "five", FullOrder(), new Order(), new int[3] })
            {
                results.Add(value switch
                {
                    null => "null",
                    int n when n > 3 => n * 2,
                    string { Length: 4 } s => s.ToUpper(),
                    Order { Customer: { Name: var name } } => name,
                    Order _ => "empty order",
                    int[] array => array.Length,
                    _ => "other",
                });
            }
            return string.Join(",", results);
        }

        public object Sorting()
        {
            var numbers = Enumerable.Range(0, 200).Select(i => i * 7919 % 211).ToArray();
            for (var i = 0; i < numbers.Length; i++)
                for (var j = 0; j < numbers.Length - 1 - i; j++)
                    if (numbers[j] > numbers[j + 1])
                        (numbers[j], numbers[j + 1]) = (numbers[j + 1], numbers[j]);
            return string.Join(",", numbers);
        }

        public unsafe object Pointers()
        {
            var numbers = new[] { 1, 2, 3 }; Use(ref numbers);
            var sum = 0; Use(ref sum);
            fixed (int* p = numbers)
                for (var i = 0; i < numbers.Length; i++)
                    sum += p[i];
            return sum;
        }

        public object Ref_locals()
        {
            var numbers = new[] { 1, 2, 3 }; Use(ref numbers);
            ref var second = ref numbers[1];
            second += 10;
            var order = FullOrder(); Use(ref order);
            ref var field = ref order.CountField;
            field = 7;
            return numbers[1] + order.CountField;
        }

        // ------------------------------------------------------------ opt out

        public object Ignored_method() => Ignored();
        [WhyNullIgnore]
        private object Ignored() => _customer.Name;

        public object Excluded_type() => new ExcludedType().Read(null);
    }

    public class ExcludedType
    {
        public object Read(Order order) => order.Customer;
    }
}
