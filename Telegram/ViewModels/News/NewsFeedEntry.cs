//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using Telegram.Td.Api;

namespace Telegram.ViewModels.News
{
    /// <summary>
    /// One row of a feed: a message or an album, and the recommendation that put it there, if any,
    /// the interests block, which has no message, or a sponsored message.
    /// </summary>
    public partial class NewsFeedEntry
    {
        public NewsFeedEntry(NewsfeedItemMessage item, NewsfeedRecommendation recommendation)
        {
            Item = item;
            Recommendation = recommendation;
            Message = item.Message;
            Oldest = item.Message;
            Newest = item.Message;
        }

        public NewsFeedEntry(NewsfeedItemMessageAlbum item, NewsfeedRecommendation recommendation)
        {
            Item = item;
            Recommendation = recommendation;
            Oldest = item.Messages[0];
            Newest = item.Messages[^1];

            // The caption of an album is on one of its messages, usually but not always the first.
            Message = Oldest;

            foreach (var message in item.Messages)
            {
                if (message.Content.HasCaption())
                {
                    Message = message;
                    break;
                }
            }
        }

        public NewsFeedEntry(NewsfeedItemInterestCategories item)
        {
            Item = item;
        }

        // The message is a stand-in with the ad's content and no chat, so that the row renders
        // through the post's own layouts.
        public NewsFeedEntry(SponsoredMessage sponsored)
        {
            Sponsored = sponsored;
            Message = new Message
            {
                Id = sponsored.MessageId,
                Content = sponsored.Content
            };
            Oldest = Message;
            Newest = Message;
        }

        public SponsoredMessage Sponsored { get; }

        public bool IsSponsored => Sponsored != null;

        /// <summary>
        /// The post a placed ad stands after.
        /// </summary>
        public NewsFeedEntry After { get; set; }

        public bool IsViewed { get; set; }

        /// <summary>
        /// Set once the row was on screen while the page was active.
        /// </summary>
        public bool IsSeen { get; set; }

        /// <summary>
        /// The row's height the last time it was laid out, which spaces the ads.
        /// </summary>
        public double Height { get; set; }

        public NewsfeedItem Item { get; }

        public bool IsInterests => Item is NewsfeedItemInterestCategories;

        public NewsfeedRecommendation Recommendation { get; }

        /// <summary>
        /// The message the row shows text for: the message itself, or the album's captioned one.
        /// </summary>
        public Message Message { get; }

        // The album's messages are in increasing identifier order, the feed is newest first: paging
        // older continues from the first of them, paging newer from the last.
        public Message Oldest { get; }

        public Message Newest { get; }

        /// <summary>
        /// The row's messages in increasing identifier order: the album's, or the one message.
        /// </summary>
        public IReadOnlyList<Message> Messages => Item is NewsfeedItemMessageAlbum album
            ? album.Messages
            : _single ??= Message != null ? new[] { Message } : Array.Empty<Message>();

        private Message[] _single;

        /// <summary>
        /// Set once Show more revealed the whole text of the expanded post, so the row keeps it
        /// when it is realized again.
        /// </summary>
        public bool IsShownWhole { get; set; }

        /// <summary>
        /// Set by <see cref="NewsViewModel.GetMessage"/> the first time the row is shown expanded.
        /// </summary>
        public MessageViewModel ViewModel { get; set; }

        public NewsMessageDelegate Delegate { get; set; }

        public NewsfeedPosition OldestPosition => new(Oldest.Date, Oldest.ChatId, Oldest.Id);

        public NewsfeedPosition NewestPosition => new(Newest.Date, Newest.ChatId, Newest.Id);

        /// <summary>
        /// A copy over the same messages, for a row whose messages changed: the list replaces the
        /// row with it, which renders it again and builds a new expanded message.
        /// </summary>
        public NewsFeedEntry Rebuild()
        {
            return Item is NewsfeedItemMessageAlbum album
                ? new NewsFeedEntry(album, Recommendation)
                : new NewsFeedEntry(Item as NewsfeedItemMessage, Recommendation);
        }

        /// <summary>
        /// The row without the given messages, or null when none of its messages is left.
        /// </summary>
        public NewsFeedEntry Without(long chatId, ISet<long> messageIds)
        {
            if (Message == null || Message.ChatId != chatId)
            {
                return this;
            }

            if (Item is not NewsfeedItemMessageAlbum album)
            {
                return messageIds.Contains(Message.Id) ? null : this;
            }

            List<Message> left = null;

            for (int i = 0; i < album.Messages.Count; i++)
            {
                if (messageIds.Contains(album.Messages[i].Id))
                {
                    if (left == null)
                    {
                        left = new List<Message>(album.Messages.Count);

                        for (int j = 0; j < i; j++)
                        {
                            left.Add(album.Messages[j]);
                        }
                    }
                }
                else
                {
                    left?.Add(album.Messages[i]);
                }
            }

            if (left == null)
            {
                return this;
            }
            else if (left.Count == 0)
            {
                return null;
            }
            else if (left.Count == 1)
            {
                return new NewsFeedEntry(new NewsfeedItemMessage(left[0], album.FirstRecommendationRank), Recommendation);
            }

            return new NewsFeedEntry(new NewsfeedItemMessageAlbum(new Vector<Message>(left), album.FirstRecommendationRank), Recommendation);
        }

        public Message Find(long chatId, long messageId)
        {
            if (Message == null || Message.ChatId != chatId)
            {
                return null;
            }

            if (Item is NewsfeedItemMessageAlbum album)
            {
                foreach (var message in album.Messages)
                {
                    if (message.Id == messageId)
                    {
                        return message;
                    }
                }

                return null;
            }

            return Message.Id == messageId ? Message : null;
        }

        /// <summary>
        /// Negative when <paramref name="x"/> comes first in the feed, i.e. is newer.
        /// </summary>
        public static int Compare(NewsfeedPosition x, NewsfeedPosition y)
        {
            if (x.Date != y.Date)
            {
                return y.Date.CompareTo(x.Date);
            }
            else if (x.ChatId != y.ChatId)
            {
                return y.ChatId.CompareTo(x.ChatId);
            }

            return y.MessageId.CompareTo(x.MessageId);
        }

        public bool Contains(long chatId, long messageId)
        {
            if (Item is NewsfeedItemMessageAlbum album)
            {
                foreach (var message in album.Messages)
                {
                    if (message.ChatId == chatId && message.Id == messageId)
                    {
                        return true;
                    }
                }

                return false;
            }

            return Message != null && Message.ChatId == chatId && Message.Id == messageId;
        }
    }
}
