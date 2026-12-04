using MasterMemory.Tests.TestStructures;
using MessagePack;
using System;
using System.Collections.Generic;
using System.Text;
using Xunit;
using System.Linq;

namespace MasterMemory.Tests
{
    public class ValidatorTest
    {
#if UNITY_2018_3_OR_NEWER
        readonly Xunit.Abstractions.ITestOutputHelper output;

        public ValidatorTest()
        {
            this.output = new Xunit.Abstractions.DebugLogTestOutputHelper();
        }
#else
        readonly ITestOutputHelper output;

        public ValidatorTest(ITestOutputHelper output)
        {
            this.output = output;
        }
#endif

        MemoryDatabase CreateDatabase(Fail[] data1)
        {

            var bin = new DatabaseBuilder()
                .Append(data1)
                .Build();

            return new MemoryDatabase(bin, new MemoryDatabaseOptions { InternString = false });
        }

        MemoryDatabase CreateDatabase(SingleMaster[] data1)
        {

            var bin = new DatabaseBuilder()
                .Append(data1)
                .Build();

            return new MemoryDatabase(bin, new MemoryDatabaseOptions { InternString = false });
        }

        MemoryDatabase CreateDatabase(SequentialCheckMaster[] data1)
        {

            var bin = new DatabaseBuilder()
                .Append(data1)
                .Build();

            return new MemoryDatabase(bin, new MemoryDatabaseOptions { InternString = false });
        }

        MemoryDatabase CreateDatabase(QuestMaster[] data1, ItemMaster[] data2)
        {

            var bin = new DatabaseBuilder()
                .Append(data1)
                .Append(data2)
                .Build();

            return new MemoryDatabase(bin, new MemoryDatabaseOptions { InternString = false });
        }

        MemoryDatabase CreateDatabase(QuestMasterEmptyValidate[] data1, ItemMasterEmptyValidate[] data2)
        {

            var bin = new DatabaseBuilder()
                .Append(data1)
                .Append(data2)
                .Build();

            return new MemoryDatabase(bin, new MemoryDatabaseOptions { InternString = false });
        }

        [Fact]
        public void Empty()
        {
            var validateResult = CreateDatabase(new QuestMaster[]
            {
            }, new ItemMaster[]
            {
            }).Validate();

            validateResult.IsValidationFailed.ShouldBeFalse();
            validateResult.FailedResults.Count.ShouldBe(0);
        }

        [Fact]
        public void PKUnique()
        {
            var validateResult = CreateDatabase(new QuestMasterEmptyValidate[]
            {
                new QuestMasterEmptyValidate { QuestId = 1 },
                new QuestMasterEmptyValidate { QuestId = 2 },
                new QuestMasterEmptyValidate { QuestId = 1 },
                new QuestMasterEmptyValidate { QuestId = 4 },
                new QuestMasterEmptyValidate { QuestId = 4 },
            }, new ItemMasterEmptyValidate[]
            {
                new ItemMasterEmptyValidate { ItemId = 1 },
                new ItemMasterEmptyValidate { ItemId = 2 },
                new ItemMasterEmptyValidate { ItemId = 2 },
            }).Validate();
            output.WriteLine(validateResult.FormatFailedResults());

            validateResult.IsValidationFailed.ShouldBeTrue();
            validateResult.FailedResults.Count.ShouldBe(3); // Q:1,4 + I:2
            var faileds = validateResult.FailedResults.OrderBy(x => x.Message).ToArray();

            faileds[0].Message.ShouldBe("Unique failed: ItemId, value = 2");
            faileds[1].Message.ShouldBe("Unique failed: QuestId, value = 1");
            faileds[2].Message.ShouldBe("Unique failed: QuestId, value = 4");
        }

        // What one key is, is decided by the comparison its index is sorted and searched by: Alias is compared with
        // OrdinalIgnoreCase, so "abc", "ABC" and "Abc" are one key, of which a lookup finds one row only.
        [Fact]
        public void UniqueByTheComparisonOfTheKey()
        {
            var db = new DatabaseBuilder().Append(new[]
            {
                new NullableStringKeyMaster { Code = "a", Alias = "abc" },
                new NullableStringKeyMaster { Code = "b", Alias = "x" },
                new NullableStringKeyMaster { Code = "c", Alias = "ABC" },
                new NullableStringKeyMaster { Code = "d", Alias = "Abc" },
                new NullableStringKeyMaster { Code = "A", Alias = "y" }, // the primary key is ordinal: "a" and "A" are two keys
                new NullableStringKeyMaster { Code = "e", Alias = null },
            }).ToMemoryDatabase();

            var validateResult = db.Validate();
            output.WriteLine(validateResult.FormatFailedResults());

            validateResult.IsValidationFailed.ShouldBeTrue();
            var messages = validateResult.FailedResults.Select(x => x.Message).ToArray();
            messages.Length.ShouldBe(2); // the second and the third row of the key
            foreach (var message in messages)
            {
                message.ShouldStartWith("Unique failed: Alias, value = ");
                message.Substring("Unique failed: Alias, value = ".Length).ToLowerInvariant().ShouldBe("abc");
            }

            // null is a key like another: once is fine, twice is not
            db.ToDatabaseBuilder().RemoveNullableStringKeyMaster("c", "d").ToMemoryDatabase().Validate().IsValidationFailed.ShouldBeFalse();
            db.ToDatabaseBuilder().RemoveNullableStringKeyMaster("c", "d")
                .AddOrReplace(new[] { new NullableStringKeyMaster { Code = "f", Alias = null } })
                .ToMemoryDatabase().Validate().FailedResults.Select(x => x.Message).ToArray()
                .ShouldBe(new[] { "Unique failed: Alias, value = " });
        }

        // test IValidator

        /*
        public interface IValidator<T>
        {
            ValidatableSet<T> GetTableSet();
            ReferenceSet<T, TRef> GetReferenceSet<TRef>();
            void Validate(Expression<Func<T, bool>> predicate);
            void Validate(Func<T, bool> predicate, string message);
            void ValidateAction(Expression<Func<bool>> predicate);
            void ValidateAction(Func<bool> predicate, string message);
            void Fail(string message);
            bool CallOnce();
        }

        ReferenceSet.Exists
        ValidatableSet.Unique
        ValidatableSet.Sequential
    */

        [Fact]
        public void Exists()
        {
            var validateResult = CreateDatabase(new QuestMaster[]
            {
                new QuestMaster { QuestId = 1, RewardItemId = 1, Name = "foo" },
                new QuestMaster { QuestId = 2, RewardItemId = 3, Name = "bar" },
                new QuestMaster { QuestId = 3, RewardItemId = 2, Name = "baz" },
                new QuestMaster { QuestId = 4, RewardItemId = 5, Name = "tako"},
                new QuestMaster { QuestId = 5, RewardItemId = 4, Name = "nano"},
            }, new ItemMaster[]
            {
                new ItemMaster { ItemId = 1 },
                new ItemMaster { ItemId = 2 },
                new ItemMaster { ItemId = 3 },
            }).Validate();
            output.WriteLine(validateResult.FormatFailedResults());
            validateResult.IsValidationFailed.ShouldBeTrue();

            validateResult.FailedResults[0].Message.ShouldBe("Exists failed: QuestMaster.RewardItemId -> ItemMaster.ItemId, value = 5, PK(QuestId) = 4");
            validateResult.FailedResults[1].Message.ShouldBe("Exists failed: QuestMaster.RewardItemId -> ItemMaster.ItemId, value = 4, PK(QuestId) = 5");
        }

        [Fact]
        public void Unique()
        {
            var validateResult = CreateDatabase(new QuestMaster[]
            {
                new QuestMaster { QuestId = 1, Name = "foo" },
                new QuestMaster { QuestId = 2, Name = "bar" },
                new QuestMaster { QuestId = 3, Name = "bar" },
                new QuestMaster { QuestId = 4, Name = "tako" },
                new QuestMaster { QuestId = 5, Name = "foo" },
            }, new ItemMaster[]
            {
                new ItemMaster { ItemId = 0 }
            }).Validate();
            output.WriteLine(validateResult.FormatFailedResults());
            validateResult.IsValidationFailed.ShouldBeTrue();

            validateResult.FailedResults[0].Message.ShouldBe("Unique failed: .Name, value = bar, PK(QuestId) = 3");
            validateResult.FailedResults[1].Message.ShouldBe("Unique failed: .Name, value = foo, PK(QuestId) = 5");
        }

        [Fact]
        public void Sequential()
        {
            {
                var validateResult = CreateDatabase(new SequentialCheckMaster[]
                {
                    new SequentialCheckMaster { Id = 1, Cost = 10 },
                    new SequentialCheckMaster { Id = 2, Cost = 11 },
                    new SequentialCheckMaster { Id = 3, Cost = 11 },
                    new SequentialCheckMaster { Id = 4, Cost = 12 },
                }).Validate();
                output.WriteLine(validateResult.FormatFailedResults());
                validateResult.IsValidationFailed.ShouldBeFalse();
            }
            {
                var validateResult = CreateDatabase(new SequentialCheckMaster[]
                {
                    new SequentialCheckMaster { Id = 1, Cost = 10 },
                    new SequentialCheckMaster { Id = 2, Cost = 11 },
                    new SequentialCheckMaster { Id = 3, Cost = 11 },
                    new SequentialCheckMaster { Id = 5, Cost = 13 },
                }).Validate();
                output.WriteLine(validateResult.FormatFailedResults());
                validateResult.IsValidationFailed.ShouldBeTrue();

                validateResult.FailedResults[0].Message.ShouldBe("Sequential failed: .Id, value = (3, 5), PK(Id) = 5");
                validateResult.FailedResults[1].Message.ShouldBe("Sequential failed: .Cost, value = (11, 13), PK(Id) = 5");
            }
        }

        [Fact]
        public void CallOnce()
        {
            _ = CreateDatabase(new SingleMaster[]
            {
                new SingleMaster { Id = 1},
                new SingleMaster { Id = 2},
                new SingleMaster { Id = 3},
                new SingleMaster { Id = 4},
            }).Validate();


            SingleMaster.CalledValidateCount.ShouldBe(4);
            SingleMaster.CalledOnceCount.ShouldBe(1);
        }

        [Fact]
        public void Validate()
        {
            var validateResult = CreateDatabase(new QuestMaster[]
            {
                new QuestMaster { QuestId = 1, RewardItemId = 1, Name = "foo", Cost = -1 },
                new QuestMaster { QuestId = 2, RewardItemId = 3, Name = "bar", Cost = 99 },
                new QuestMaster { QuestId = 3, RewardItemId = 2, Name = "baz", Cost = 100 },
                new QuestMaster { QuestId = 4, RewardItemId = 3, Name = "tao", Cost = 101 },
                new QuestMaster { QuestId = 5, RewardItemId = 3, Name = "nao", Cost = 33 },
            }, new ItemMaster[]
            {
                new ItemMaster { ItemId = 1 },
                new ItemMaster { ItemId = 2 },
                new ItemMaster { ItemId = 3 },
            }).Validate();
            output.WriteLine(validateResult.FormatFailedResults());
            validateResult.IsValidationFailed.ShouldBeTrue();

            validateResult.FailedResults[0].Message.ShouldBe("Validate failed: >= 0!!!, PK(QuestId) = 1");
            validateResult.FailedResults[1].Message.ShouldBe("Validate failed: (this.Cost <= 100), Cost = 101, PK(QuestId) = 4");
        }

        [Fact]
        public void ValidateAction()
        {
            var validateResult = CreateDatabase(new QuestMaster[]
             {
                new QuestMaster { QuestId = 1, RewardItemId = 1, Name = "foo", Cost = -100 },
                new QuestMaster { QuestId = 2, RewardItemId = 3, Name = "bar", Cost = 99 },
                new QuestMaster { QuestId = 3, RewardItemId = 2, Name = "baz", Cost = 100 },
                new QuestMaster { QuestId = 4, RewardItemId = 3, Name = "tao", Cost = 1001 },
                new QuestMaster { QuestId = 5, RewardItemId = 3, Name = "nao", Cost = 33 },
             }, new ItemMaster[]
             {
                new ItemMaster { ItemId = 1 },
                new ItemMaster { ItemId = 2 },
                new ItemMaster { ItemId = 3 },
             }).Validate();
            output.WriteLine(validateResult.FormatFailedResults());
            validateResult.IsValidationFailed.ShouldBeTrue();

            var results = validateResult.FailedResults.Select(x => x.Message).Where(x => x.Contains("ValidateAction faile")).ToArray();

            results[0].ShouldBe("ValidateAction failed: >= -90!!!, PK(QuestId) = 1");
            results[1].ShouldBe("ValidateAction failed: (value(MasterMemory.Tests.TestStructures.QuestMaster).Cost <= 1000), PK(QuestId) = 4");
        }

        [Fact]
        public void Fail()
        {
            var validateResult = CreateDatabase(new Fail[]
            {
                new Fail { Id = 1},
                new Fail { Id = 2},
                new Fail { Id = 3},
            }).Validate();
            output.WriteLine(validateResult.FormatFailedResults());
            validateResult.IsValidationFailed.ShouldBeTrue();

            var msg = validateResult.FailedResults.Select(x => x.Message).ToArray();
            msg[0].ShouldBe("Failed Id:1, PK(Id) = 1");
            msg[1].ShouldBe("Failed Id:2, PK(Id) = 2");
            msg[2].ShouldBe("Failed Id:3, PK(Id) = 3");
        }
    }
}
