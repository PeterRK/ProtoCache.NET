// Copyright (c) 2027, Ruan Kunliang.
// Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file.

using Google.Protobuf.Reflection;
using System.Runtime.CompilerServices;

namespace ProtoCache {
    internal sealed record WritePlan(FieldDescriptor[] Fields, bool IsAlias) {
        private static readonly ConditionalWeakTable<MessageDescriptor, WritePlan> plans = new();
        private static readonly ConditionalWeakTable<FileDescriptor, string> syntaxes = new();

        internal static WritePlan Get(MessageDescriptor descriptor) => plans.GetValue(descriptor, BuildGraph);

        private static WritePlan BuildGraph(MessageDescriptor root) {
            // Follow active schema references even for absent fields and empty containers.
            // Publish only after the whole graph passes, including cycles back to the root.
            var pending = new Stack<MessageDescriptor>();
            var built = new Dictionary<MessageDescriptor, WritePlan>();
            pending.Push(root);
            while (pending.TryPop(out var type)) {
                if (built.ContainsKey(type) || (type != root && plans.TryGetValue(type, out _))) {
                    continue;
                }
                built.Add(type, BuildPlan(type, pending));
            }
            foreach (var (type, plan) in built) {
                if (type != root) plans.TryAdd(type, plan);
            }
            return built[root];
        }

        private static void RequireProto3(FileDescriptor file) {
            // ToProto clones the file descriptor, so read its syntax once per file.
            if (syntaxes.GetValue(file, static f => f.ToProto().Syntax) != "proto3") {
                throw new ArgumentException($"ProtoCache requires proto3: {file.Name}");
            }
        }

        private static void CheckContainingTypes(MessageDescriptor? type) {
            for (; type != null; type = type.ContainingType) {
                if (type.GetOptions()?.Deprecated == true) {
                    throw new ArgumentException($"cannot serialize deprecated message {type.FullName}");
                }
                if (!type.Fields.InFieldNumberOrder().Any(f => f.GetOptions()?.Deprecated != true)) {
                    throw new ArgumentException($"message has no active fields: {type.FullName}");
                }
            }
        }

        private static WritePlan BuildPlan(MessageDescriptor descriptor, Stack<MessageDescriptor> pending) {
            RequireProto3(descriptor.File);
            CheckContainingTypes(descriptor.ContainingType);
            if (descriptor.GetOptions()?.Deprecated == true) {
                throw new ArgumentException($"cannot serialize deprecated message {descriptor.FullName}");
            }

            // Retired fields reserve their numbers and count toward density.
            var declared = descriptor.Fields.InFieldNumberOrder();
            int maxId = declared.Count == 0 ? 0 : declared[^1].FieldNumber;
            if (maxId > 12 + 25 * 255) {
                throw new ArgumentException($"too many fields in {descriptor.FullName}");
            }
            if (maxId - declared.Count > 6 && maxId > declared.Count * 2) {
                throw new ArgumentException($"message {descriptor.FullName} is too sparse");
            }

            var fields = new List<FieldDescriptor>(declared.Count);
            bool isAlias = false;
            foreach (var field in declared) {
                bool retired = field.GetOptions()?.Deprecated == true;
                if (field.Name is "_" or "_x_") {
                    if (declared.Count != 1 || field.FieldNumber != 1 || !field.IsRepeated) {
                        throw new ArgumentException($"container alias must be the only field, repeated and numbered 1: {field.FullName}");
                    }
                    if (retired) {
                        throw new ArgumentException($"deprecate the container alias message instead of its field: {field.FullName}");
                    }
                    isAlias = true;
                }
                if (retired) {
                    continue;
                }
                var value = field.IsMap ? MapValue(field) : field;
                if (value.FieldType == FieldType.Message) {
                    pending.Push(value.MessageType);
                } else if (value.FieldType == FieldType.Enum) {
                    var type = value.EnumType;
                    RequireProto3(type.File);
                    CheckContainingTypes(type.ContainingType);
                    if (type.GetOptions()?.Deprecated == true) {
                        throw new ArgumentException($"cannot serialize deprecated enum {type.FullName}");
                    }
                }
                fields.Add(field);
            }
            if (fields.Count == 0) {
                throw new ArgumentException($"message has no active fields: {descriptor.FullName}");
            }
            return new WritePlan(fields.ToArray(), isAlias);
        }

        private static FieldDescriptor MapValue(FieldDescriptor field) {
            var entry = field.MessageType.Fields.InFieldNumberOrder();
            if (entry.Count != 2 || entry[0].FieldNumber != 1 || entry[1].FieldNumber != 2) {
                throw new ArgumentException($"invalid map entry in {field.FullName}");
            }
            var key = entry[0];
            if (key.FieldType is not (FieldType.String
                or FieldType.Int32 or FieldType.SInt32 or FieldType.SFixed32 or FieldType.UInt32 or FieldType.Fixed32
                or FieldType.Int64 or FieldType.SInt64 or FieldType.SFixed64 or FieldType.UInt64 or FieldType.Fixed64)) {
                throw new ArgumentException($"unsupported map key type {key.FieldType} in {field.FullName}");
            }
            return entry[1];
        }
    }
}
